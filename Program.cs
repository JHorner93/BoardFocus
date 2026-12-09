using BoardFocus;

if (args.Contains("--check"))
    return SelfCheck.Run();

var builder = WebApplication.CreateBuilder(args);
if (string.IsNullOrWhiteSpace(builder.Configuration["urls"])
    && string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ASPNETCORE_URLS")))
{
    builder.WebHost.UseUrls("http://127.0.0.1:5080");
}

builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.TypeInfoResolverChain.Insert(0, AppJsonContext.Default);
});

var dataPath = Path.Combine(builder.Environment.ContentRootPath, "data", "board.json");
BoardStore store;
try
{
    store = new BoardStore(dataPath);
}
catch (InvalidOperationException ex)
{
    Console.Error.WriteLine(ex.Message);
    return 1;
}
catch (Exception ex)
{
    Console.Error.WriteLine("Could not open the board. " + ex.Message);
    return 1;
}

builder.Services.AddSingleton(store);
var app = builder.Build();

app.UseExceptionHandler(handler =>
{
    handler.Run(async context =>
    {
        context.Response.StatusCode = StatusCodes.Status500InternalServerError;
        await context.Response.WriteAsJsonAsync(
            new ErrorBody("Something went wrong while handling that request."),
            AppJsonContext.Default.ErrorBody);
    });
});

app.Use(async (context, next) =>
{
    context.Response.Headers["X-Content-Type-Options"] = "nosniff";
    context.Response.Headers["Referrer-Policy"] = "no-referrer";
    context.Response.Headers["Content-Security-Policy"] =
        "default-src 'self'; style-src 'self'; script-src 'self'; img-src 'self' data:; connect-src 'self'";
    if (context.Request.Path.StartsWithSegments("/api"))
        context.Response.Headers["Cache-Control"] = "no-store";
    await next();
});

app.UseDefaultFiles();
app.UseStaticFiles(new StaticFileOptions
{
    OnPrepareResponse = context => context.Context.Response.Headers.CacheControl = "no-cache"
});

app.MapGet("/favicon.ico", () => Results.File(
    Path.Combine(app.Environment.WebRootPath, "favicon.svg"),
    "image/svg+xml"));

var api = app.MapGroup("/api");
api.MapGet("/board", (BoardStore board) => Results.Bytes(board.Snapshot, "application/json; charset=utf-8"));
api.MapPost("/projects", (ProjectBody? body, BoardStore board) => From(board, board.CreateProject(body)));
api.MapPut("/projects/{id}", (string id, ProjectBody? body, BoardStore board) => From(board, board.UpdateProject(id, body)));
api.MapPost("/columns", (NameBody? body, BoardStore board) => From(board, board.CreateColumn(body)));
api.MapPut("/columns/{id}", (string id, NameBody? body, BoardStore board) => From(board, board.RenameColumn(id, body)));
api.MapDelete("/columns/{id}", (string id, BoardStore board) => From(board, board.DeleteColumn(id)));
api.MapPost("/columns/order", (OrderBody? body, BoardStore board) => From(board, board.OrderColumns(body)));
api.MapPost("/issues", (CreateIssue? body, BoardStore board) => From(board, board.CreateIssue(body)));
api.MapPut("/issues/{id}", (string id, UpdateIssue? body, BoardStore board) => From(board, board.UpdateIssue(id, body)));
api.MapPost("/issues/{id}/move", (string id, MoveIssue? body, BoardStore board) => From(board, board.MoveIssue(id, body)));
api.MapDelete("/issues/{id}", (string id, BoardStore board) => From(board, board.DeleteIssue(id)));
api.MapPost("/issues/{id}/comments", (string id, CommentBody? body, BoardStore board) => From(board, board.AddComment(id, body)));
api.MapDelete("/issues/{id}/comments/{commentId}", (string id, string commentId, BoardStore board) => From(board, board.DeleteComment(id, commentId)));

app.MapFallback((HttpContext context) =>
{
    if (context.Request.Path.StartsWithSegments("/api"))
    {
        return Results.Json(
            new ErrorBody("That address does not exist."),
            AppJsonContext.Default.ErrorBody,
            statusCode: StatusCodes.Status404NotFound);
    }

    return Results.File(Path.Combine(app.Environment.WebRootPath, "index.html"), "text/html; charset=utf-8");
});

app.Run();
store.Dispose();
return 0;

static IResult From(BoardStore store, StoreResult result)
{
    if (result.IsOk)
        return Results.Bytes(store.Snapshot, "application/json; charset=utf-8");
    return Results.Json(new ErrorBody(result.Error!), AppJsonContext.Default.ErrorBody, statusCode: result.Status);
}
