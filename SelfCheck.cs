using System.Text;
using System.Text.Json;

namespace BoardFocus;

public static class SelfCheck
{
    public static int Run()
    {
        var directory = Path.Combine(Path.GetTempPath(), "boardfocus-" + Guid.NewGuid().ToString("N"));
        BoardStore? store = null;
        try
        {
            Directory.CreateDirectory(directory);
            var path = Path.Combine(directory, "board.json");
            store = new BoardStore(path);
            var seed = Read(store);
            Expect(seed.Projects.Count == 1 && seed.Projects[0].Key == "BF", "seed project");
            Expect(seed.Columns.Count == 5, "seed columns");
            Expect(seed.Issues.Count == 9, "seed issues");
            Expect(seed.Projects[0].NextNumber == 10, "next number");
            var json = Encoding.UTF8.GetString(store.Snapshot);
            Expect(json.Contains("\"projects\"", StringComparison.Ordinal), "camelCase projects");
            Expect(!json.Contains("\"Projects\"", StringComparison.Ordinal), "no PascalCase");
            Expect(File.ReadAllBytes(path).AsSpan().SequenceEqual(store.Snapshot), "disk matches snapshot");
            Expect(!File.Exists(path + ".tmp"), "temp file removed");

            try
            {
                var second = new BoardStore(path);
                second.Dispose();
                throw new InvalidOperationException("A second instance was allowed to open the board.");
            }
            catch (InvalidOperationException ex) when (ex.Message.Contains("already running", StringComparison.Ordinal))
            {
            }

            var before = store.Snapshot;
            var rejected = store.CreateIssue(new CreateIssue(null, null, "  ", null, "nope", null, null, null, null));
            Expect(!rejected.IsOk && rejected.Status == 400, "blank title rejected");
            Expect(store.Snapshot.AsSpan().SequenceEqual(before), "rejected write keeps the snapshot");

            var created = store.CreateIssue(new CreateIssue(
                null, "col-todo", "Ship the filter", "Fast path", "Story", "High", "  Sam  ", ["UI", "ui", "api"], 3));
            Expect(created.IsOk, created.Error ?? "create");
            var afterCreate = Read(store);
            var added = afterCreate.Issues.Single(issue => issue.Title == "Ship the filter");
            Expect(added.Number == 10, "issue number");
            Expect(added.Type == "story" && added.Priority == "high", "normalized choice");
            Expect(added.Assignee == "Sam", "trimmed assignee");
            Expect(added.Labels.SequenceEqual(["ui", "api"]), "labels normalized");
            Expect(afterCreate.Projects[0].NextNumber == 11, "number advances");

            var unchanged = added.UpdatedUtc;
            var same = store.UpdateIssue(added.Id, new UpdateIssue(
                added.Title, added.Description, added.Type, added.Priority, added.Assignee, added.Labels, added.Points));
            Expect(same.IsOk, "same update");
            Expect(Read(store).Issues.Single(issue => issue.Id == added.Id).UpdatedUtc == unchanged, "unchanged update skips the write");

            var cleared = store.UpdateIssue(added.Id, new UpdateIssue(
                added.Title, added.Description, added.Type, added.Priority, added.Assignee, added.Labels, 0));
            Expect(cleared.IsOk, "clear points");
            Expect(Read(store).Issues.Single(issue => issue.Id == added.Id).Points is null, "points cleared");

            var bug = Read(store).Issues.Single(issue => issue.Id == "i3");
            Expect(bug.Comments.Count == 2, "seed comments");
            Expect(store.AddComment(bug.Id, new CommentBody("Checked on a restart.")).IsOk, "comment");
            Expect(Read(store).Issues.Single(issue => issue.Id == "i3").Comments.Count == 3, "comment stored");
            var commentId = Read(store).Issues.Single(issue => issue.Id == "i3").Comments[^1].Id;
            Expect(store.DeleteComment(bug.Id, commentId).IsOk, "delete comment");
            Expect(Read(store).Issues.Single(issue => issue.Id == "i3").Comments.Count == 2, "comment removed");

            var todo = Read(store).Columns.Single(column => column.Name == "To Do");
            var review = Read(store).Columns.Single(column => column.Name == "Review");
            var reviewTop = Read(store).Issues.Where(issue => issue.ColumnId == review.Id).OrderBy(issue => issue.Order).First();
            Expect(store.MoveIssue(added.Id, new MoveIssue(review.Id, reviewTop.Id)).IsOk, "move");
            var moved = Read(store).Issues.Where(issue => issue.ColumnId == review.Id).OrderBy(issue => issue.Order).Select(issue => issue.Id).ToList();
            Expect(moved[0] == added.Id && moved[1] == reviewTop.Id, "moved before the review card");
            Expect(store.MoveIssue(added.Id, new MoveIssue(todo.Id, reviewTop.Id)).Status == 400, "target must be in the column");
            Expect(store.MoveIssue(added.Id, new MoveIssue(review.Id, added.Id)).Status == 400, "cannot move before itself");

            Expect(store.DeleteIssue(added.Id).IsOk, "delete issue");
            var next = store.CreateIssue(new CreateIssue(null, null, "After a delete", null, null, null, null, null, null));
            Expect(next.IsOk, next.Error ?? "recreate");
            Expect(Read(store).Issues.Single(issue => issue.Title == "After a delete").Number == 11, "numbers are not reused");

            Expect(store.CreateProject(new ProjectBody("Website", "BF")).Status == 409, "duplicate key");
            Expect(store.CreateProject(new ProjectBody("Website", "web")).IsOk, "create project");
            var website = Read(store).Projects.Single(project => project.Name == "Website");
            Expect(website.Key == "WEB", "key uppercased");
            var webIssue = store.CreateIssue(new CreateIssue(website.Id, null, "Home page", null, null, null, null, null, null));
            Expect(webIssue.IsOk, webIssue.Error ?? "web issue");
            Expect(Read(store).Issues.Single(issue => issue.Title == "Home page").Number == 1, "numbers start per project");

            var backlog = Read(store).Columns.Single(column => column.Name == "Backlog");
            Expect(store.DeleteColumn(backlog.Id).Status == 409, "column with issues stays");
            Expect(store.CreateColumn(new NameBody("Later")).IsOk, "add column");
            var later = Read(store).Columns.Single(column => column.Name == "Later");
            Expect(store.RenameColumn(later.Id, new NameBody("Later")).IsOk, "same name");
            Expect(store.RenameColumn(later.Id, new NameBody("Icebox")).IsOk, "rename");
            var order = Read(store).Columns.Select(column => column.Id).ToList();
            var rotated = order.Skip(1).Concat(order.Take(1)).ToList();
            Expect(store.OrderColumns(new OrderBody(rotated)).IsOk, "reorder");
            Expect(Read(store).Columns.Select(column => column.Id).SequenceEqual(rotated), "column order saved");
            Expect(store.OrderColumns(new OrderBody([order[0], order[0]])).Status == 400, "bad column order");
            var icebox = Read(store).Columns.Single(column => column.Name == "Icebox");
            Expect(store.DeleteColumn(icebox.Id).IsOk, "delete empty column");

            store.Dispose();
            store = new BoardStore(path);
            Expect(Read(store).Issues.Any(issue => issue.Title == "Home page"), "reload keeps issues");
            Expect(Read(store).Columns[0].Id == rotated[0], "reload keeps column order");

            store.Dispose();
            var broken = Read(store);
            broken.Issues[0].ColumnId = "missing";
            File.WriteAllBytes(path, JsonSerializer.SerializeToUtf8Bytes(broken, AppJsonContext.Default.BoardDocument));
            store = new BoardStore(path);
            var repaired = Read(store);
            Expect(repaired.Columns.Any(column => column.Id == repaired.Issues[0].ColumnId), "orphan column repaired");

            store.Dispose();
            File.WriteAllText(path, "{");
            store = new BoardStore(path);
            Expect(File.Exists(path + ".bad"), "corrupt file backed up");
            Expect(Read(store).Issues.Count == 9, "corrupt file reseeded");

            Console.WriteLine("BoardFocus check passed.");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("BoardFocus check failed.");
            Console.Error.WriteLine(ex);
            return 1;
        }
        finally
        {
            store?.Dispose();
            try
            {
                if (Directory.Exists(directory)) Directory.Delete(directory, true);
            }
            catch (IOException)
            {
            }
        }
    }

    static BoardDocument Read(BoardStore store) =>
        JsonSerializer.Deserialize(store.Snapshot, AppJsonContext.Default.BoardDocument)
        ?? throw new InvalidOperationException("Snapshot did not deserialize.");

    static void Expect(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
