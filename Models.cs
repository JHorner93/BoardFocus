using System.Text.Json.Serialization;

namespace BoardFocus;

public static class Kinds
{
    public static readonly string[] Types = ["story", "task", "bug"];
    public static readonly string[] Priorities = ["highest", "high", "medium", "low", "lowest"];
}

public static class Limits
{
    public const int Title = 180;
    public const int Description = 8000;
    public const int Comment = 4000;
    public const int Assignee = 40;
    public const int Label = 24;
    public const int Labels = 8;
    public const int ColumnName = 40;
    public const int Columns = 20;
    public const int ProjectName = 60;
    public const int Projects = 50;
    public const int Issues = 20000;
    public const int Comments = 500;
    public const int Points = 100;
}

public sealed class BoardDocument
{
    public List<Project> Projects { get; set; } = [];
    public List<Column> Columns { get; set; } = [];
    public List<Issue> Issues { get; set; } = [];

    public static BoardDocument CreateSeed()
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        long Ago(int hours) => now - hours * 3_600_000L;

        var issues = new List<Issue>();
        Issue Add(
            string id,
            int number,
            string title,
            string description,
            string type,
            string priority,
            string columnId,
            int order,
            string assignee,
            int? points,
            int createdHours,
            int updatedHours,
            params string[] labels)
        {
            var issue = new Issue
            {
                Id = id,
                ProjectId = "p-boardfocus",
                Number = number,
                Title = title,
                Description = description,
                Type = type,
                Priority = priority,
                ColumnId = columnId,
                Order = order,
                Assignee = assignee,
                Points = points,
                CreatedUtc = Ago(createdHours),
                UpdatedUtc = Ago(updatedHours),
                Labels = [.. labels],
                Comments = []
            };
            issues.Add(issue);
            return issue;
        }

        Add("i1", 1, "Drag a card to another column",
            "Pick up a card and drop it on a column. The new order is saved immediately.\n\nCards labeled sample are starter data. Delete them one by one, or use Clear samples in the header.",
            "story", "medium", "col-done", 0, "James", 2, 80, 6, "sample", "ui");
        Add("i2", 2, "Board data is saved on this machine",
            "Issues live in data/board.json next to the app. The file is replaced atomically, and the running app keeps the board in memory.",
            "task", "low", "col-done", 1, "James", 2, 70, 8, "sample", "storage");
        var bug = Add("i3", 3, "Sample bug for the review column",
            "This is an example bug. Open it, change the priority, and leave a comment.",
            "bug", "highest", "col-review", 0, "Sam", 1, 26, 3, "sample");
        bug.Comments.Add(new Comment
        {
            Id = "c1",
            Text = "This is a sample comment so the issue panel is not empty.",
            CreatedUtc = Ago(5)
        });
        bug.Comments.Add(new Comment
        {
            Id = "c2",
            Text = "Delete it with the comment, or clear every sample issue from the header.",
            CreatedUtc = Ago(4)
        });
        Add("i4", 4, "Open a card to edit the details",
            "The panel on the right updates the title, description, type, priority, assignee, points, and labels.",
            "story", "high", "col-progress", 0, "James", 3, 20, 1, "sample", "ui");
        Add("i5", 5, "Filter by search, type, and assignee",
            "The header filters the cards on this page. Search matches the key, title, description, and labels. Press / to focus search, and c to create an issue.",
            "task", "medium", "col-progress", 1, "", 1, 18, 2, "sample");
        Add("i6", 6, "Add labels to group related work",
            "Labels are short names such as ui or api. Separate them with commas.",
            "story", "medium", "col-todo", 0, "Sam", 2, 16, 9, "sample");
        Add("i7", 7, "Write a comment when a decision is made",
            "Comments stay with the issue. They are stored in the same local file.",
            "task", "low", "col-todo", 1, "", null, 14, 10, "sample");
        Add("i8", 8, "Create another project from the header",
            "Each project has its own key, so issue numbers look like BF-8. The board can show one project or all of them.",
            "story", "medium", "col-backlog", 0, "", 3, 12, 11, "sample");
        Add("i9", 9, "Leave rough ideas in the backlog",
            "A backlog column is just a column. Rename it by double-clicking the header, and drag the header to reorder the board.",
            "task", "lowest", "col-backlog", 1, "", null, 10, 10, "sample");

        return new BoardDocument
        {
            Projects =
            [
                new Project
                {
                    Id = "p-boardfocus",
                    Key = "BF",
                    Name = "BoardFocus",
                    NextNumber = 10
                }
            ],
            Columns =
            [
                new Column { Id = "col-backlog", Name = "Backlog" },
                new Column { Id = "col-todo", Name = "To Do" },
                new Column { Id = "col-progress", Name = "In Progress" },
                new Column { Id = "col-review", Name = "Review" },
                new Column { Id = "col-done", Name = "Done" }
            ],
            Issues = issues
        };
    }
}

public sealed class Project
{
    public string Id { get; set; } = "";
    public string Key { get; set; } = "";
    public string Name { get; set; } = "";
    public int NextNumber { get; set; } = 1;
}

public sealed class Column
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
}

public sealed class Issue
{
    public string Id { get; set; } = "";
    public string ProjectId { get; set; } = "";
    public int Number { get; set; }
    public string Title { get; set; } = "";
    public string Description { get; set; } = "";
    public string Type { get; set; } = "task";
    public string Priority { get; set; } = "medium";
    public string ColumnId { get; set; } = "";
    public int Order { get; set; }
    public string Assignee { get; set; } = "";
    public List<string> Labels { get; set; } = [];
    public int? Points { get; set; }
    public long CreatedUtc { get; set; }
    public long UpdatedUtc { get; set; }
    public List<Comment> Comments { get; set; } = [];
}

public sealed class Comment
{
    public string Id { get; set; } = "";
    public string Text { get; set; } = "";
    public long CreatedUtc { get; set; }
}

public sealed record ProjectBody(string? Name, string? Key);
public sealed record NameBody(string? Name);
public sealed record OrderBody(List<string>? Ids);

public sealed record CreateIssue(
    string? ProjectId,
    string? ColumnId,
    string? Title,
    string? Description,
    string? Type,
    string? Priority,
    string? Assignee,
    List<string>? Labels,
    int? Points);

public sealed record UpdateIssue(
    string? Title,
    string? Description,
    string? Type,
    string? Priority,
    string? Assignee,
    List<string>? Labels,
    int? Points);

public sealed record MoveIssue(string? ColumnId, string? BeforeId);
public sealed record CommentBody(string? Text);
public sealed record ErrorBody(string Error);

public readonly record struct StoreResult(int Status, string? Error)
{
    public bool IsOk => Error is null;
    public static StoreResult Ok() => new(200, null);
    public static StoreResult Bad(string error) => new(400, error);
    public static StoreResult Missing(string error) => new(404, error);
    public static StoreResult Conflict(string error) => new(409, error);
    public static StoreResult Fail(int status, string error) => new(status, error);
}

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    PropertyNameCaseInsensitive = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(BoardDocument))]
[JsonSerializable(typeof(ErrorBody))]
[JsonSerializable(typeof(ProjectBody))]
[JsonSerializable(typeof(NameBody))]
[JsonSerializable(typeof(OrderBody))]
[JsonSerializable(typeof(CreateIssue))]
[JsonSerializable(typeof(UpdateIssue))]
[JsonSerializable(typeof(MoveIssue))]
[JsonSerializable(typeof(CommentBody))]
public partial class AppJsonContext : JsonSerializerContext
{
}
