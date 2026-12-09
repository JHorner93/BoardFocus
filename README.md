# BoardFocus

A local Jira-style board for project tracking. One C# process, no NuGet packages, and no frontend build.

The board stays in memory. `GET /api/board` returns a snapshot that was already serialized, so opening the page does not rebuild the JSON. Filters run in the browser. A change is written to `data/board.json` with an atomic replace after the bytes are on disk.

## Run

```powershell
dotnet run
```

Open http://127.0.0.1:5080

The board listens on loopback only. Issue data stays in `data/board.json` and is not committed.

```powershell
dotnet run -- --check
```

`--check` runs the store against a temporary file and does not start the server.

To use another port:

```powershell
dotnet run --urls http://127.0.0.1:5090
```

Only one instance can open a data file. A second launch stops with "BoardFocus is already running."

## Using the board

- Drag a card between columns, or change **Column** in the issue panel.
- Drag a column header to reorder the board. Double-click the name to rename it.
- `c` creates an issue. `/` focuses search.
- Each project has its own key, so numbers look like `BF-14`.
- The first launch includes sample issues. **Clear samples** removes them.

## Layout

`Program.cs` is the web host. `BoardStore.cs` owns the file lock, the in-memory board, and the snapshot. `wwwroot` is plain HTML, CSS, and JavaScript.
