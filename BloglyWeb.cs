namespace Blogly
{
    static class BloglyWeb
    {
        private static readonly TimeSpan DatabaseTimeout = TimeSpan.FromSeconds(5);

        public static void Run(string[] args)
        {
            var port = 5088;
            for (var i = 0; i < args.Length; i++) {
                if (args[i] == "--port" && i + 1 < args.Length && int.TryParse(args[i + 1], out var parsed) && parsed is > 0 and < 65536) {
                    port = parsed;
                }
            }

            var url = $"http://127.0.0.1:{port}";
            Environment.SetEnvironmentVariable("ASPNETCORE_ENVIRONMENT", "Production");
            Environment.SetEnvironmentVariable("ASPNETCORE_URLS", url);

            var builder = WebApplication.CreateBuilder(new WebApplicationOptions
            {
                Args = Array.Empty<string>()
            });
            builder.Logging.AddFilter((_, level) => level >= LogLevel.Warning);
            builder.WebHost.UseUrls(url);

            var app = builder.Build();
            var listener = new ListenManager();
            app.Lifetime.ApplicationStopping.Register(() => listener.Stop());

            app.Use(async (context, next) =>
            {
                context.Response.Headers["X-Content-Type-Options"] = "nosniff";
                context.Response.Headers["X-Frame-Options"] = "DENY";
                context.Response.Headers["Referrer-Policy"] = "no-referrer";
                context.Response.Headers["Content-Security-Policy"] =
                    "default-src 'self'; style-src 'self'; script-src 'self'; img-src 'self'; base-uri 'none'; form-action 'self'; frame-ancestors 'none'";

                var host = context.Request.Host.Host;
                var hostAllowed = host.Equals("127.0.0.1", StringComparison.OrdinalIgnoreCase)
                    || host.Equals("localhost", StringComparison.OrdinalIgnoreCase);
                if (!hostAllowed || context.Request.Host.Port != port) {
                    context.Response.StatusCode = StatusCodes.Status403Forbidden;
                    await context.Response.WriteAsJsonAsync(new { error = "Blogly only accepts requests on the local UI address." });
                    return;
                }

                if (HttpMethods.IsPost(context.Request.Method) || HttpMethods.IsPut(context.Request.Method)) {
                    var site = context.Request.Headers["Sec-Fetch-Site"].ToString();
                    if (site.Equals("cross-site", StringComparison.OrdinalIgnoreCase) || site.Equals("same-site", StringComparison.OrdinalIgnoreCase)) {
                        context.Response.StatusCode = StatusCodes.Status403Forbidden;
                        await context.Response.WriteAsJsonAsync(new { error = "Cross-site request blocked." });
                        return;
                    }

                    if (context.Request.Headers.TryGetValue("Origin", out var originValues)) {
                        var origin = originValues.ToString();
                        var allowedOrigin = origin.Equals($"http://127.0.0.1:{port}", StringComparison.OrdinalIgnoreCase)
                            || origin.Equals($"http://localhost:{port}", StringComparison.OrdinalIgnoreCase);
                        if (!string.IsNullOrEmpty(origin) && !allowedOrigin) {
                            context.Response.StatusCode = StatusCodes.Status403Forbidden;
                            await context.Response.WriteAsJsonAsync(new { error = "Request origin was rejected." });
                            return;
                        }
                    }
                }

                await next();
            });

            app.UseDefaultFiles();
            app.UseStaticFiles(new StaticFileOptions
            {
                OnPrepareResponse = ctx =>
                {
                    ctx.Context.Response.Headers["Cache-Control"] = "no-store";
                }
            });

            app.MapGet("/api/health", () => Results.Json(new { ok = true }));

            app.MapGet("/api/defaults", () => Results.Json(new { workspace = BloglyCore.DefaultWorkspace }));

            app.MapGet("/api/posts", () =>
            {
                try {
                    var posts = BloglyCore.ListLocalPosts(DatabaseTimeout).Select(post => ToJson(post, includeContent: false));
                    return Results.Json(posts);
                } catch (Exception ex) {
                    return DatabaseFailure(ex);
                }
            });

            app.MapGet("/api/posts/{subId:int}", (int subId) =>
            {
                try {
                    var post = BloglyCore.FindLocalPost(subId, DatabaseTimeout);
                    if (post == null) {
                        return Results.NotFound(new { error = "Post not found." });
                    }
                    return Results.Json(ToJson(post, includeContent: true));
                } catch (Exception ex) {
                    return DatabaseFailure(ex);
                }
            });

            app.MapGet("/api/posts/{subId:int}/file", (int subId, string? workspace) =>
            {
                var located = LocatePostFile(subId, workspace);
                if (located.Error != null) {
                    return located.Error;
                }
                if (!File.Exists(located.Path)) {
                    return Results.Json(new { path = located.Path, content = "", missing = true });
                }
                return Results.Json(new { path = located.Path, content = File.ReadAllText(located.Path), missing = false });
            });

            app.MapPut("/api/posts/{subId:int}/file", (int subId, FileWriteBody body) =>
            {
                var located = LocatePostFile(subId, body.Workspace);
                if (located.Error != null) {
                    return located.Error;
                }
                if (body.Content == null) {
                    return Results.BadRequest(new { error = "Content is required." });
                }

                var tempPath = located.Path + "." + Guid.NewGuid().ToString("n") + ".tmp";
                try {
                    File.WriteAllText(tempPath, body.Content);
                    File.Move(tempPath, located.Path!, true);
                } catch (DirectoryNotFoundException) {
                    return Results.BadRequest(new { error = "Workspace directory does not exist." });
                } catch (Exception ex) {
                    return Results.BadRequest(new { error = BloglyCore.PublicError(ex) });
                } finally {
                    if (File.Exists(tempPath)) {
                        File.Delete(tempPath);
                    }
                }

                return Results.Json(new { path = located.Path, bytes = body.Content.Length });
            });

            app.MapPost("/api/posts", (CreatePostBody body) =>
            {
                var title = body.Title ?? "";
                var uri = body.Uri ?? "";
                var type = string.IsNullOrEmpty(body.Type) ? "blog" : body.Type;
                var workspace = string.IsNullOrWhiteSpace(body.Workspace) ? BloglyCore.DefaultWorkspace : body.Workspace.Trim();
                if (string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(uri)) {
                    return Results.BadRequest(new { error = "Title and uri are required." });
                }
                if (uri.Contains('/') || uri.Contains('\\') || uri.Contains("..")) {
                    return Results.BadRequest(new { error = "Uri cannot contain a path." });
                }
                if (!Directory.Exists(workspace)) {
                    return Results.BadRequest(new { error = "Workspace directory does not exist." });
                }

                try {
                    var created = BloglyCore.CreatePost(
                        title,
                        uri,
                        body.Image ?? "",
                        body.Video ?? "",
                        body.Keywords ?? "",
                        type,
                        body.Preview ?? "",
                        workspace,
                        body.OpenInVsCode);
                    var listening = false;
                    string? listenError = null;
                    if (body.Listen && created.SubId != null) {
                        listenError = listener.Start(created.SubId.Value, workspace);
                        if (listenError == null) {
                            listening = listener.WaitForListening(TimeSpan.FromSeconds(8));
                        }
                    }

                    return Results.Json(new
                    {
                        subId = created.SubId,
                        uri = created.Uri,
                        title = created.Title,
                        type = created.Type,
                        path = Path.Combine(workspace, uri + ".html"),
                        listening,
                        error = listenError
                    });
                } catch (Exception ex) {
                    return DatabaseFailure(ex);
                }
            });

            app.MapGet("/api/listen", () => Results.Json(DescribeListen(listener)));

            app.MapPost("/api/listen/start", (ListenBody body) =>
            {
                if (string.IsNullOrWhiteSpace(body.Workspace)) {
                    return Results.BadRequest(new { error = "Workspace is required." });
                }
                var workspace = body.Workspace.Trim();
                if (!Directory.Exists(workspace)) {
                    return Results.BadRequest(new { error = "Workspace directory does not exist." });
                }

                Post? post;
                try {
                    post = BloglyCore.FindLocalPost(body.SubId, DatabaseTimeout);
                } catch (Exception ex) {
                    return DatabaseFailure(ex);
                }
                if (post == null) {
                    return Results.NotFound(new { error = "Post not found." });
                }
                if (string.IsNullOrWhiteSpace(post.Uri)) {
                    return Results.BadRequest(new { error = "Post has no uri." });
                }
                if (PostFilePath(workspace, post.Uri) == null) {
                    return Results.BadRequest(new { error = "Post file is outside the workspace." });
                }

                var error = listener.Start(body.SubId, workspace);
                if (error != null) {
                    return Results.Json(new { error }, statusCode: StatusCodes.Status409Conflict);
                }
                listener.WaitForListening(TimeSpan.FromSeconds(8));
                return Results.Json(DescribeListen(listener));
            });

            app.MapPost("/api/listen/stop", () =>
            {
                listener.Stop();
                return Results.Json(DescribeListen(listener));
            });

            app.MapPost("/api/migrate", (MigrateBody body) =>
            {
                if (string.IsNullOrWhiteSpace(body.Source) || string.IsNullOrWhiteSpace(body.Destination)) {
                    return Results.BadRequest(new { error = "Source and destination connection strings are required." });
                }

                try {
                    BloglyCore.Migrate(body.Source, body.Destination);
                    return Results.Json(new { message = "Posts missing from the destination were copied." });
                } catch (Exception ex) when (ex.Message.Contains("at least 1 request", StringComparison.OrdinalIgnoreCase)) {
                    return Results.Json(new { message = "No new posts to add. The destination already has every source post." });
                } catch (Exception ex) {
                    return Results.Json(new { error = BloglyCore.PublicError(ex) }, statusCode: StatusCodes.Status400BadRequest);
                }
            });

            app.MapPost("/api/generate", (GenerateBody body) =>
            {
                if (string.IsNullOrWhiteSpace(body.ConnectionString) || string.IsNullOrWhiteSpace(body.RoutesPath) || string.IsNullOrWhiteSpace(body.SitemapPath)) {
                    return Results.BadRequest(new { error = "Connection string, routes path, and sitemap path are required." });
                }

                try {
                    BloglyCore.Generate(body.ConnectionString.Trim(), body.RoutesPath.Trim(), body.SitemapPath.Trim());
                    return Results.Json(new
                    {
                        message = "Routes and sitemap written.",
                        routesPath = body.RoutesPath.Trim(),
                        sitemapPath = body.SitemapPath.Trim()
                    });
                } catch (Exception ex) {
                    return Results.Json(new { error = BloglyCore.PublicError(ex) }, statusCode: StatusCodes.Status400BadRequest);
                }
            });

            app.MapPost("/api/crosspost", async (CrosspostBody body) =>
            {
                var platform = (body.Platform ?? "").Trim().ToLowerInvariant();
                if (platform is not ("medium" or "dev" or "hashnode")) {
                    return Results.BadRequest(new { error = "Platform must be medium, dev, or hashnode." });
                }
                if (string.IsNullOrWhiteSpace(body.Workspace)) {
                    return Results.BadRequest(new { error = "Workspace is required." });
                }

                string? credential1;
                string? credential2;
                if (platform == "medium") {
                    if (string.IsNullOrWhiteSpace(body.MediumUserId) || string.IsNullOrWhiteSpace(body.MediumToken)) {
                        return Results.BadRequest(new { error = "Medium user id and token are required." });
                    }
                    credential1 = body.MediumUserId;
                    credential2 = body.MediumToken;
                } else if (platform == "hashnode") {
                    if (string.IsNullOrWhiteSpace(body.PublicationId) || string.IsNullOrWhiteSpace(body.HashnodeToken)) {
                        return Results.BadRequest(new { error = "Hashnode publication id and token are required." });
                    }
                    credential1 = body.PublicationId;
                    credential2 = body.HashnodeToken;
                } else {
                    if (string.IsNullOrWhiteSpace(body.DevToken)) {
                        return Results.BadRequest(new { error = "DEV API key is required." });
                    }
                    credential1 = body.DevToken;
                    credential2 = null;
                }

                try {
                    var message = await BloglyCore.Crosspost(platform, body.SubId.ToString(), body.Workspace.Trim(), credential1, credential2);
                    return Results.Json(new { message = ScrubSecrets(message, credential1, credential2, body.MediumToken, body.HashnodeToken, body.DevToken) });
                } catch (Exception ex) {
                    return Results.Json(new { error = ScrubSecrets(BloglyCore.PublicError(ex), credential1, credential2, body.MediumToken, body.HashnodeToken, body.DevToken) }, statusCode: StatusCodes.Status400BadRequest);
                }
            });

            Console.WriteLine($"Blogly UI listening on {url}");
            app.Urls.Clear();
            app.Run(url);
        }

        private static object DescribeListen(ListenManager listener)
        {
            var snapshot = listener.Snapshot();
            string? databaseContent = null;
            string? fileContent = null;
            string? uri = null;
            string? title = null;
            bool? inSync = null;
            if (snapshot.SubId != null) {
                try {
                    var post = BloglyCore.FindLocalPost(snapshot.SubId.Value, DatabaseTimeout);
                    if (post != null) {
                        databaseContent = post.Content;
                        uri = post.Uri;
                        title = post.Title;
                        if (!string.IsNullOrWhiteSpace(post.Uri) && snapshot.Workspace != null) {
                            var path = PostFilePath(snapshot.Workspace, post.Uri);
                            if (path != null && File.Exists(path)) {
                                fileContent = File.ReadAllText(path);
                            }
                        }
                    }
                } catch (Exception ex) {
                    snapshot.Error ??= BloglyCore.PublicError(ex);
                }
                if (fileContent != null) {
                    inSync = fileContent == (databaseContent ?? "");
                }
            }

            return new
            {
                running = snapshot.Running,
                subId = snapshot.SubId,
                workspace = snapshot.Workspace,
                phase = snapshot.Phase,
                syncCount = snapshot.SyncCount,
                lastSync = snapshot.LastSync,
                error = snapshot.Error,
                log = snapshot.Log,
                databaseContent,
                fileContent,
                inSync,
                uri,
                title
            };
        }

        private static LocatedFile LocatePostFile(int subId, string? workspace)
        {
            if (string.IsNullOrWhiteSpace(workspace)) {
                return LocatedFile.Fail(Results.BadRequest(new { error = "Workspace is required." }));
            }

            Post? post;
            try {
                post = BloglyCore.FindLocalPost(subId, DatabaseTimeout);
            } catch (Exception ex) {
                return LocatedFile.Fail(DatabaseFailure(ex));
            }
            if (post == null) {
                return LocatedFile.Fail(Results.NotFound(new { error = "Post not found." }));
            }
            if (string.IsNullOrWhiteSpace(post.Uri)) {
                return LocatedFile.Fail(Results.BadRequest(new { error = "Post has no uri." }));
            }

            var path = PostFilePath(workspace.Trim(), post.Uri);
            if (path == null) {
                return LocatedFile.Fail(Results.BadRequest(new { error = "Post file is outside the workspace." }));
            }
            return new LocatedFile(path, null);
        }

        private static string? PostFilePath(string workspaceDirectory, string uri)
        {
            var root = Path.GetFullPath(workspaceDirectory);
            var full = Path.GetFullPath(Path.Combine(root, uri + ".html"));
            var prefix = root.EndsWith(Path.DirectorySeparatorChar) ? root : root + Path.DirectorySeparatorChar;
            if (!full.StartsWith(prefix, StringComparison.Ordinal)) {
                return null;
            }
            return full;
        }

        private static IResult DatabaseFailure(Exception exception)
        {
            return Results.Json(new { error = "Could not reach the local database. " + BloglyCore.PublicError(exception) }, statusCode: StatusCodes.Status503ServiceUnavailable);
        }

        private static string ScrubSecrets(string message, params string?[] secrets)
        {
            var text = BloglyCore.Sanitize(message);
            foreach (var secret in secrets) {
                if (!string.IsNullOrEmpty(secret) && secret.Length >= 6) {
                    text = text.Replace(secret, "(redacted)");
                }
            }
            return text;
        }

        private static object ToJson(Post post, bool includeContent)
        {
            return new
            {
                subId = post.SubId,
                uri = post.Uri,
                title = post.Title,
                type = post.Type,
                image = post.Image,
                video = post.Video,
                preview = post.Preview,
                date = post.Date,
                keywords = post.Keywords,
                content = includeContent ? post.Content : null
            };
        }

        private readonly record struct LocatedFile(string? Path, IResult? Error)
        {
            public static LocatedFile Fail(IResult error) => new(null, error);
        }
    }

    sealed class ListenManager
    {
        private readonly object _gate = new();
        private CancellationTokenSource? _cts;
        private Task? _task;
        private int _generation;
        private bool _running;
        private int? _subId;
        private string? _workspace;
        private string? _phase;
        private int _syncCount;
        private DateTimeOffset? _lastSync;
        private string? _error;
        private readonly List<string> _log = new();

        public string? Start(int subId, string workspace)
        {
            if (!Stop()) {
                return "The current listener is still shutting down.";
            }

            var cts = new CancellationTokenSource();
            int generation;
            lock (_gate) {
                generation = ++_generation;
                _cts = cts;
                _running = true;
                _subId = subId;
                _workspace = workspace;
                _phase = "Starting";
                _syncCount = 0;
                _lastSync = null;
                _error = null;
                _log.Clear();
                _task = Task.Factory.StartNew(() =>
                {
                    try {
                        BloglyCore.StartListening(
                            subId.ToString(),
                            workspace,
                            cts.Token,
                            message => AppendLog(generation, message),
                            () => MarkSynced(generation),
                            TimeSpan.FromSeconds(5));
                    } catch (Exception ex) {
                        SetError(generation, ex);
                    } finally {
                        MarkStopped(generation);
                    }
                }, TaskCreationOptions.LongRunning);
            }

            return null;
        }

        public bool WaitForListening(TimeSpan timeout)
        {
            var start = Environment.TickCount64;
            var limit = (long)timeout.TotalMilliseconds;
            while (Environment.TickCount64 - start < limit) {
                var snapshot = Snapshot();
                if (snapshot.Phase == "Listening for file changes...") return true;
                if (!string.IsNullOrEmpty(snapshot.Error) || !snapshot.Running) return false;
                Thread.Sleep(40);
            }
            return false;
        }

        public bool Stop()
        {
            CancellationTokenSource? cts;
            Task? task;
            lock (_gate) {
                cts = _cts;
                task = _task;
                _cts = null;
            }

            cts?.Cancel();
            var stopped = true;
            if (task != null) {
                try {
                    stopped = task.Wait(TimeSpan.FromSeconds(5));
                } catch (AggregateException) {
                    stopped = true;
                }
            }
            cts?.Dispose();
            return stopped;
        }

        public ListenSnapshot Snapshot()
        {
            lock (_gate) {
                return new ListenSnapshot
                {
                    Running = _running,
                    SubId = _subId,
                    Workspace = _workspace,
                    Phase = _phase,
                    SyncCount = _syncCount,
                    LastSync = _lastSync,
                    Error = _error,
                    Log = new List<string>(_log)
                };
            }
        }

        private void AppendLog(int generation, string message)
        {
            lock (_gate) {
                if (generation != _generation) return;
                if (message != "Changes detected!" && _log.Count > 0 && _log[^1] == message) {
                    _phase = message;
                    return;
                }
                _log.Add(message);
                if (_log.Count > 40) {
                    _log.RemoveAt(0);
                }
                _phase = message;
            }
        }

        private void MarkSynced(int generation)
        {
            lock (_gate) {
                if (generation != _generation) return;
                _syncCount++;
                _lastSync = DateTimeOffset.UtcNow;
                _phase = "Changes detected!";
            }
        }

        private void SetError(int generation, Exception exception)
        {
            lock (_gate) {
                if (generation != _generation) return;
                _error = BloglyCore.PublicError(exception);
                _phase = "Stopped";
            }
        }

        private void MarkStopped(int generation)
        {
            lock (_gate) {
                if (generation != _generation) return;
                _running = false;
                if (string.IsNullOrEmpty(_error)) {
                    _phase = "Stopped";
                }
            }
        }
    }

    sealed class ListenSnapshot
    {
        public bool Running { get; set; }
        public int? SubId { get; set; }
        public string? Workspace { get; set; }
        public string? Phase { get; set; }
        public int SyncCount { get; set; }
        public DateTimeOffset? LastSync { get; set; }
        public string? Error { get; set; }
        public List<string> Log { get; set; } = new();
    }

    public sealed class CreatePostBody
    {
        public string? Title { get; set; }
        public string? Uri { get; set; }
        public string? Image { get; set; }
        public string? Video { get; set; }
        public string? Keywords { get; set; }
        public string? Type { get; set; }
        public string? Preview { get; set; }
        public string? Workspace { get; set; }
        public bool OpenInVsCode { get; set; }
        public bool Listen { get; set; }
    }

    public sealed class FileWriteBody
    {
        public string? Workspace { get; set; }
        public string? Content { get; set; }
    }

    public sealed class ListenBody
    {
        public int SubId { get; set; }
        public string? Workspace { get; set; }
    }

    public sealed class MigrateBody
    {
        public string? Source { get; set; }
        public string? Destination { get; set; }
    }

    public sealed class GenerateBody
    {
        public string? ConnectionString { get; set; }
        public string? RoutesPath { get; set; }
        public string? SitemapPath { get; set; }
    }

    public sealed class CrosspostBody
    {
        public string? Platform { get; set; }
        public int SubId { get; set; }
        public string? Workspace { get; set; }
        public string? MediumUserId { get; set; }
        public string? MediumToken { get; set; }
        public string? PublicationId { get; set; }
        public string? HashnodeToken { get; set; }
        public string? DevToken { get; set; }
    }
}
