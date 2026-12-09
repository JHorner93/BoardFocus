using System.Text.Json;

namespace BoardFocus;

// One process owns the file. A second launch fails instead of writing over the first.
public sealed class BoardStore : IDisposable
{
    readonly object _gate = new();
    readonly string _path;
    FileStream? _lock;
    BoardDocument _doc = new();

    // Published only after the file replace, so a reader never sees a write that did not land.
    byte[] _snapshot = [];

    public BoardStore(string path)
    {
        _path = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(_path)!;
        Directory.CreateDirectory(directory);
        try
        {
            _lock = new FileStream(
                _path + ".lock",
                FileMode.OpenOrCreate,
                FileAccess.ReadWrite,
                FileShare.None,
                1,
                FileOptions.DeleteOnClose);
        }
        catch (IOException)
        {
            throw new InvalidOperationException("BoardFocus is already running.");
        }

        Load();
    }

    public byte[] Snapshot => Volatile.Read(ref _snapshot);

    public StoreResult CreateProject(ProjectBody? request)
    {
        lock (_gate)
        {
            if (request is null) return StoreResult.Bad("The request body is required.");
            if (_doc.Projects.Count >= Limits.Projects)
                return StoreResult.Bad("The board is limited to 50 projects.");
            var error = NormalizeProject(request.Name, request.Key, null, out var name, out var key);
            if (error is not null) return error.Value;
            _doc.Projects.Add(new Project { Id = NewId(), Key = key, Name = name, NextNumber = 1 });
            return Commit();
        }
    }

    public StoreResult UpdateProject(string id, ProjectBody? request)
    {
        lock (_gate)
        {
            if (request is null) return StoreResult.Bad("The request body is required.");
            var project = FindProject(id);
            if (project is null) return StoreResult.Missing("That project does not exist.");
            var error = NormalizeProject(request.Name, request.Key, id, out var name, out var key);
            if (error is not null) return error.Value;
            if (project.Name == name && project.Key == key) return StoreResult.Ok();
            project.Name = name;
            project.Key = key;
            return Commit();
        }
    }

    public StoreResult CreateColumn(NameBody? request)
    {
        lock (_gate)
        {
            if (request is null) return StoreResult.Bad("The request body is required.");
            if (_doc.Columns.Count >= Limits.Columns)
                return StoreResult.Bad("A board can have at most 20 columns.");
            var error = RequireName(request.Name, Limits.ColumnName, "A column name", out var name);
            if (error is not null) return StoreResult.Bad(error);
            _doc.Columns.Add(new Column { Id = NewId(), Name = name });
            return Commit();
        }
    }

    public StoreResult RenameColumn(string id, NameBody? request)
    {
        lock (_gate)
        {
            if (request is null) return StoreResult.Bad("The request body is required.");
            var column = FindColumn(id);
            if (column is null) return StoreResult.Missing("That column does not exist.");
            var error = RequireName(request.Name, Limits.ColumnName, "A column name", out var name);
            if (error is not null) return StoreResult.Bad(error);
            if (column.Name == name) return StoreResult.Ok();
            column.Name = name;
            return Commit();
        }
    }

    public StoreResult DeleteColumn(string id)
    {
        lock (_gate)
        {
            var column = FindColumn(id);
            if (column is null) return StoreResult.Missing("That column does not exist.");
            if (_doc.Columns.Count == 1) return StoreResult.Bad("The board needs at least one column.");
            if (_doc.Issues.Any(issue => issue.ColumnId == id))
                return StoreResult.Conflict("Move the issues out of this column first.");
            _doc.Columns.Remove(column);
            return Commit();
        }
    }

    public StoreResult OrderColumns(OrderBody? request)
    {
        lock (_gate)
        {
            if (request?.Ids is null || request.Ids.Count != _doc.Columns.Count)
                return StoreResult.Bad("Column order must list every column once.");

            var seen = new HashSet<string>(StringComparer.Ordinal);
            var next = new List<Column>(request.Ids.Count);
            foreach (var id in request.Ids)
            {
                if (string.IsNullOrWhiteSpace(id) || !seen.Add(id))
                    return StoreResult.Bad("Column order must list every column once.");
                var column = FindColumn(id);
                if (column is null) return StoreResult.Missing("That column does not exist.");
                next.Add(column);
            }

            if (next.Select(column => column.Id).SequenceEqual(_doc.Columns.Select(column => column.Id)))
                return StoreResult.Ok();

            _doc.Columns = next;
            return Commit();
        }
    }

    public StoreResult CreateIssue(CreateIssue? request)
    {
        lock (_gate)
        {
            if (request is null) return StoreResult.Bad("The request body is required.");
            if (_doc.Projects.Count == 0 || _doc.Columns.Count == 0)
                return StoreResult.Bad("The board has no project or column.");
            if (_doc.Issues.Count >= Limits.Issues)
                return StoreResult.Bad("The board is limited to 20000 issues.");

            var project = string.IsNullOrWhiteSpace(request.ProjectId)
                ? _doc.Projects[0]
                : FindProject(request.ProjectId);
            if (project is null) return StoreResult.Missing("That project does not exist.");

            var column = string.IsNullOrWhiteSpace(request.ColumnId)
                ? _doc.Columns[0]
                : FindColumn(request.ColumnId);
            if (column is null) return StoreResult.Missing("That column does not exist.");

            var error = ReadFields(request.Title, request.Description, request.Type, request.Priority, request.Assignee, request.Labels, request.Points, out var fields);
            if (error is not null) return error.Value;

            var now = Now();
            _doc.Issues.Add(new Issue
            {
                Id = NewId(),
                ProjectId = project.Id,
                Number = project.NextNumber,
                Title = fields.Title,
                Description = fields.Description,
                Type = fields.Type,
                Priority = fields.Priority,
                ColumnId = column.Id,
                Order = _doc.Issues.Count(issue => issue.ColumnId == column.Id),
                Assignee = fields.Assignee,
                Labels = fields.Labels,
                Points = fields.Points,
                CreatedUtc = now,
                UpdatedUtc = now,
                Comments = []
            });
            project.NextNumber++;
            return Commit();
        }
    }

    public StoreResult UpdateIssue(string id, UpdateIssue? request)
    {
        lock (_gate)
        {
            if (request is null) return StoreResult.Bad("The request body is required.");
            var issue = FindIssue(id);
            if (issue is null) return StoreResult.Missing("That issue does not exist.");
            var error = ReadFields(request.Title, request.Description, request.Type, request.Priority, request.Assignee, request.Labels, request.Points, out var fields);
            if (error is not null) return error.Value;
            if (issue.Title == fields.Title
                && issue.Description == fields.Description
                && issue.Type == fields.Type
                && issue.Priority == fields.Priority
                && issue.Assignee == fields.Assignee
                && issue.Points == fields.Points
                && issue.Labels.SequenceEqual(fields.Labels))
            {
                return StoreResult.Ok();
            }

            issue.Title = fields.Title;
            issue.Description = fields.Description;
            issue.Type = fields.Type;
            issue.Priority = fields.Priority;
            issue.Assignee = fields.Assignee;
            issue.Labels = fields.Labels;
            issue.Points = fields.Points;
            issue.UpdatedUtc = Now();
            return Commit();
        }
    }

    public StoreResult MoveIssue(string id, MoveIssue? request)
    {
        lock (_gate)
        {
            if (request is null) return StoreResult.Bad("The request body is required.");
            var issue = FindIssue(id);
            if (issue is null) return StoreResult.Missing("That issue does not exist.");
            if (string.IsNullOrWhiteSpace(request.ColumnId))
                return StoreResult.Bad("A column is required.");
            var column = FindColumn(request.ColumnId);
            if (column is null) return StoreResult.Missing("That column does not exist.");

            Issue? before = null;
            if (!string.IsNullOrEmpty(request.BeforeId))
            {
                if (request.BeforeId == id)
                    return StoreResult.Bad("An issue cannot be moved before itself.");
                before = FindIssue(request.BeforeId);
                if (before is null) return StoreResult.Missing("The drop target does not exist.");
                if (before.ColumnId != column.Id)
                    return StoreResult.Bad("The drop target is not in that column.");
            }

            var ordered = _doc.Issues
                .Where(item => item.ColumnId == column.Id && item.Id != issue.Id)
                .OrderBy(item => item.Order)
                .ThenBy(item => item.Number)
                .ToList();
            var index = ordered.Count;
            if (before is not null)
            {
                index = ordered.FindIndex(item => item.Id == before.Id);
                if (index < 0) index = ordered.Count;
            }

            ordered.Insert(index, issue);
            var current = _doc.Issues
                .Where(item => item.ColumnId == column.Id)
                .OrderBy(item => item.Order)
                .ThenBy(item => item.Number)
                .Select(item => item.Id);
            if (issue.ColumnId == column.Id && current.SequenceEqual(ordered.Select(item => item.Id)))
                return StoreResult.Ok();

            issue.ColumnId = column.Id;
            issue.UpdatedUtc = Now();
            for (var position = 0; position < ordered.Count; position++)
                ordered[position].Order = position;
            return Commit();
        }
    }

    public StoreResult DeleteIssue(string id)
    {
        lock (_gate)
        {
            var removed = _doc.Issues.RemoveAll(issue => issue.Id == id);
            if (removed == 0) return StoreResult.Missing("That issue does not exist.");
            return Commit();
        }
    }

    public StoreResult AddComment(string id, CommentBody? request)
    {
        lock (_gate)
        {
            if (request is null) return StoreResult.Bad("The request body is required.");
            var issue = FindIssue(id);
            if (issue is null) return StoreResult.Missing("That issue does not exist.");
            issue.Comments ??= [];
            if (issue.Comments.Count >= Limits.Comments)
                return StoreResult.Bad("This issue has too many comments.");
            var error = CleanMultiline(request.Text, Limits.Comment, "A comment", out var text);
            if (error is not null) return StoreResult.Bad(error);
            if (text.Length == 0) return StoreResult.Bad("A comment is required.");
            var now = Now();
            issue.Comments.Add(new Comment { Id = NewId(), Text = text, CreatedUtc = now });
            issue.UpdatedUtc = now;
            return Commit();
        }
    }

    public StoreResult DeleteComment(string issueId, string commentId)
    {
        lock (_gate)
        {
            var issue = FindIssue(issueId);
            if (issue is null) return StoreResult.Missing("That issue does not exist.");
            issue.Comments ??= [];
            var removed = issue.Comments.RemoveAll(comment => comment.Id == commentId);
            if (removed == 0) return StoreResult.Missing("That comment does not exist.");
            issue.UpdatedUtc = Now();
            return Commit();
        }
    }

    public void Dispose()
    {
        _lock?.Dispose();
        _lock = null;
    }

    StoreResult Commit()
    {
        try
        {
            Persist();
            return StoreResult.Ok();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SafeReload();
            return StoreResult.Fail(500, "Could not save the board. " + ex.Message);
        }
    }

    void Load()
    {
        if (!File.Exists(_path) || new FileInfo(_path).Length == 0)
        {
            _doc = BoardDocument.CreateSeed();
            Persist();
            return;
        }

        try
        {
            var loaded = JsonSerializer.Deserialize(File.ReadAllBytes(_path), AppJsonContext.Default.BoardDocument);
            if (loaded is null)
            {
                BackupCorrupt();
                _doc = BoardDocument.CreateSeed();
                Persist();
                return;
            }

            _doc = loaded;
        }
        catch (JsonException)
        {
            BackupCorrupt();
            _doc = BoardDocument.CreateSeed();
            Persist();
            return;
        }

        if (Repair()) Persist();
        else Publish(JsonSerializer.SerializeToUtf8Bytes(_doc, AppJsonContext.Default.BoardDocument));
    }

    void SafeReload()
    {
        try
        {
            if (!File.Exists(_path) || new FileInfo(_path).Length == 0)
            {
                _doc = BoardDocument.CreateSeed();
                Publish(JsonSerializer.SerializeToUtf8Bytes(_doc, AppJsonContext.Default.BoardDocument));
                return;
            }

            _doc = JsonSerializer.Deserialize(File.ReadAllBytes(_path), AppJsonContext.Default.BoardDocument)
                ?? BoardDocument.CreateSeed();
            Repair();
            Publish(JsonSerializer.SerializeToUtf8Bytes(_doc, AppJsonContext.Default.BoardDocument));
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("Could not reload the board. " + ex.Message);
        }
    }

    bool Repair()
    {
        var changed = false;
        if (_doc.Projects is null)
        {
            _doc.Projects = [];
            changed = true;
        }

        if (_doc.Columns is null)
        {
            _doc.Columns = [];
            changed = true;
        }

        if (_doc.Issues is null)
        {
            _doc.Issues = [];
            changed = true;
        }

        if (_doc.Projects.Count == 0)
        {
            _doc = BoardDocument.CreateSeed();
            return true;
        }

        if (_doc.Columns.Count == 0)
        {
            _doc.Columns.Add(new Column { Id = NewId(), Name = "To Do" });
            changed = true;
        }

        var projectIds = _doc.Projects.Select(project => project.Id).ToHashSet(StringComparer.Ordinal);
        var columnIds = _doc.Columns.Select(column => column.Id).ToHashSet(StringComparer.Ordinal);

        foreach (var project in _doc.Projects)
        {
            var max = 0;
            foreach (var issue in _doc.Issues)
            {
                if (issue.ProjectId == project.Id && issue.Number > max) max = issue.Number;
            }

            if (project.NextNumber <= max)
            {
                project.NextNumber = max + 1;
                changed = true;
            }
        }

        foreach (var issue in _doc.Issues)
        {
            if (issue.Labels is null)
            {
                issue.Labels = [];
                changed = true;
            }

            if (issue.Comments is null)
            {
                issue.Comments = [];
                changed = true;
            }

            issue.Title ??= "";
            issue.Description ??= "";
            issue.Assignee ??= "";
            if (!projectIds.Contains(issue.ProjectId))
            {
                issue.ProjectId = _doc.Projects[0].Id;
                changed = true;
            }

            if (!columnIds.Contains(issue.ColumnId))
            {
                issue.ColumnId = _doc.Columns[0].Id;
                changed = true;
            }

            if (Array.IndexOf(Kinds.Types, issue.Type) < 0)
            {
                issue.Type = "task";
                changed = true;
            }

            if (Array.IndexOf(Kinds.Priorities, issue.Priority) < 0)
            {
                issue.Priority = "medium";
                changed = true;
            }
        }

        foreach (var column in _doc.Columns)
        {
            var ordered = _doc.Issues
                .Where(issue => issue.ColumnId == column.Id)
                .OrderBy(issue => issue.Order)
                .ThenBy(issue => issue.Number)
                .ToList();
            for (var index = 0; index < ordered.Count; index++)
            {
                if (ordered[index].Order != index)
                {
                    ordered[index].Order = index;
                    changed = true;
                }
            }
        }

        return changed;
    }

    void Persist()
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(_doc, AppJsonContext.Default.BoardDocument);
        WriteAtomic(_path, bytes);
        Publish(bytes);
    }

    void Publish(byte[] bytes) => Volatile.Write(ref _snapshot, bytes);

    void BackupCorrupt()
    {
        try
        {
            File.Copy(_path, _path + ".bad", true);
        }
        catch (IOException)
        {
        }
    }

    static void WriteAtomic(string path, byte[] bytes)
    {
        var temporary = path + ".tmp";
        using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
        {
            stream.Write(bytes);
            stream.Flush(true);
        }

        const int tries = 3;
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                if (File.Exists(path)) File.Replace(temporary, path, null, true);
                else File.Move(temporary, path);
                return;
            }
            catch (IOException) when (attempt < tries)
            {
                Thread.Sleep(20 * attempt);
            }
        }
    }

    StoreResult? NormalizeProject(string? nameValue, string? keyValue, string? currentId, out string name, out string key)
    {
        name = "";
        key = "";
        var nameError = RequireName(nameValue, Limits.ProjectName, "A project name", out name);
        if (nameError is not null) return StoreResult.Bad(nameError);
        var keyError = NormalizeKey(keyValue, out key);
        if (keyError is not null) return StoreResult.Bad(keyError);
        var normalizedKey = key;
        if (_doc.Projects.Any(project => project.Id != currentId && project.Key == normalizedKey))
            return StoreResult.Conflict("That project key is already used.");
        return null;
    }

    StoreResult? ReadFields(
        string? titleValue,
        string? descriptionValue,
        string? typeValue,
        string? priorityValue,
        string? assigneeValue,
        List<string>? labelValue,
        int? pointValue,
        out Fields fields)
    {
        fields = default;
        var titleError = RequireName(titleValue, Limits.Title, "A title", out var title);
        if (titleError is not null) return StoreResult.Bad(titleError);
        var descriptionError = CleanMultiline(descriptionValue, Limits.Description, "A description", out var description);
        if (descriptionError is not null) return StoreResult.Bad(descriptionError);
        var typeError = NormalizeChoice(typeValue, Kinds.Types, "task", "Type must be story, task, or bug.", out var type);
        if (typeError is not null) return StoreResult.Bad(typeError);
        var priorityError = NormalizeChoice(priorityValue, Kinds.Priorities, "medium", "Priority must be highest, high, medium, low, or lowest.", out var priority);
        if (priorityError is not null) return StoreResult.Bad(priorityError);
        var assigneeError = NormalizeAssignee(assigneeValue, out var assignee);
        if (assigneeError is not null) return StoreResult.Bad(assigneeError);
        var labelError = NormalizeLabels(labelValue, out var labels);
        if (labelError is not null) return StoreResult.Bad(labelError);
        var pointError = NormalizePoints(pointValue, out var points);
        if (pointError is not null) return StoreResult.Bad(pointError);
        fields = new Fields(title, description, type, priority, assignee, labels, points);
        return null;
    }

    Project? FindProject(string id) => _doc.Projects.FirstOrDefault(project => project.Id == id);
    Column? FindColumn(string? id) => _doc.Columns.FirstOrDefault(column => column.Id == id);
    Issue? FindIssue(string id) => _doc.Issues.FirstOrDefault(issue => issue.Id == id);

    static string? RequireName(string? value, int max, string label, out string name)
    {
        name = value?.Trim() ?? "";
        if (name.Length == 0 || name.Length > max)
            return $"{label} must be 1 to {max} characters.";
        if (name.Any(char.IsControl))
            return $"{label} cannot contain control characters.";
        return null;
    }

    static string? NormalizeKey(string? value, out string key)
    {
        key = value?.Trim().ToUpperInvariant() ?? "";
        if (key.Length is < 2 or > 5 || key.Any(character => !char.IsAsciiLetter(character)))
            return "A project key is 2 to 5 letters.";
        return null;
    }

    static string? NormalizeChoice(string? value, string[] allowed, string fallback, string error, out string choice)
    {
        choice = string.IsNullOrWhiteSpace(value) ? fallback : value.Trim().ToLowerInvariant();
        if (Array.IndexOf(allowed, choice) < 0)
        {
            choice = fallback;
            return error;
        }

        return null;
    }

    static string? NormalizeAssignee(string? value, out string assignee)
    {
        assignee = value?.Trim() ?? "";
        if (assignee.Length > Limits.Assignee) return "Assignee must be at most 40 characters.";
        if (assignee.Any(char.IsControl)) return "Assignee cannot contain control characters.";
        return null;
    }

    static string? NormalizeLabels(List<string>? input, out List<string> labels)
    {
        labels = [];
        if (input is null) return null;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var raw in input)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            var label = raw.Trim().ToLowerInvariant();
            if (label.Length is 0 or > Limits.Label || !IsLabel(label))
                return "Labels are 1 to 24 letters, numbers, or hyphens.";
            if (!seen.Add(label)) continue;
            labels.Add(label);
            if (labels.Count > Limits.Labels) return "An issue can have at most 8 labels.";
        }

        return null;
    }

    static bool IsLabel(string value)
    {
        if (value.Length == 0 || !char.IsAsciiLetterOrDigit(value[0])) return false;
        foreach (var character in value)
        {
            if (!char.IsAsciiLetterOrDigit(character) && character != '-') return false;
        }

        return true;
    }

    static string? NormalizePoints(int? value, out int? points)
    {
        if (value is null or 0)
        {
            points = null;
            return null;
        }

        if (value < 1 || value > Limits.Points)
        {
            points = null;
            return "Points are a whole number from 1 to 100.";
        }

        points = value;
        return null;
    }

    static string? CleanMultiline(string? value, int max, string label, out string text)
    {
        text = (value ?? "").Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Trim();
        if (text.Length > max)
        {
            text = "";
            return $"{label} must be at most {max} characters.";
        }

        if (text.Any(character => char.IsControl(character) && character != '\n' && character != '\t'))
        {
            text = "";
            return $"{label} contains unsupported control characters.";
        }

        return null;
    }

    static long Now() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    static string NewId() => Guid.NewGuid().ToString("N")[..12];

    readonly record struct Fields(
        string Title,
        string Description,
        string Type,
        string Priority,
        string Assignee,
        List<string> Labels,
        int? Points);
}
