using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Hosting;

static class Editor
{
    record Request(string name = "", int i = -1, string pos = "", Definition? def = null);
    public static WebApplication Create(int port, Layout layout, Dashboard dashboard, Actions actions)
    {
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { ContentRootPath = AppContext.BaseDirectory, Args = [] });
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options =>
        {
            options.ListenLocalhost(port);
            options.Limits.MaxRequestBodySize = 524288;
        });
        var app = builder.Build();
        string html = Assets.Read("ui.html");
        app.Use(async (ctx, next) =>
        {
            var req = ctx.Request;
            ctx.Response.Headers.CacheControl = "no-store";
            ctx.Response.Headers["X-Frame-Options"] = "DENY";
            ctx.Response.Headers["Content-Security-Policy"] = "default-src 'self'; style-src 'self' 'unsafe-inline'; script-src 'self' 'unsafe-inline'; frame-ancestors 'none'";
            if (req.Host.Value != $"localhost:{port}" ||
               (req.Headers.ContainsKey("Origin") && req.Headers.Origin != $"http://localhost:{port}") ||
               (req.Method == "POST" && (req.Headers["X-Deck"] != "1" || !req.HasJsonContentType())))
            {
                ctx.Response.StatusCode = 403;
                await ctx.Response.WriteAsJsonAsync(new { error = "Forbidden" }); return;
            }
            try { await next(ctx); }
            catch (Exception e) when (!ctx.Response.HasStarted && !ctx.RequestAborted.IsCancellationRequested)
            {
                bool invalid = e is ArgumentException or JsonException or BadHttpRequestException;
                ctx.Response.StatusCode = invalid ? 400 : 500;
                if (!invalid) AppLog.Write("Editor: " + e.Message);
                await ctx.Response.WriteAsJsonAsync(new { error = invalid ? e.Message : "Request failed. Check deck.log." });
            }
        });
        app.MapGet("/", () => Results.Content(html, "text/html; charset=utf-8"));
        app.MapGet("/favicon.ico", () => Results.NoContent());
        // One small batch per visualizer frame, independent of the page metadata poll.
        app.MapGet("/api/spectrum", (int bars, int rows) =>
        {
            if (bars is < 4 or > 28 || bars % 4 != 0 || rows is < 1 or > 2) return Results.BadRequest();
            var values = Spectrum.Read(bars);
            var segments = new int[bars / 4 * rows][];
            for (int i = 0; i < segments.Length; i++)
                segments[i] = Mural.KeySegments(values, i / rows, i % rows, rows);
            return Results.Json(new { segments, fps = dashboard.Fps, active = Spectrum.Active });
        });
        app.MapGet("/api/pages", () => Results.Json(new
        {
            pages = layout.Snapshot.Keys.Prepend("live"),
            device = layout.Current,
            colors = Layout.Colors,
            commands = Layout.Commands.OrderBy(p => p.Key).Select(p => new { name = p.Key, info = p.Value })
        }, Layout.Json));
        app.MapGet("/api/page", (string name) =>
        {
            var pages = layout.Snapshot;
            if (!Layout.Has(pages, name)) return Results.NotFound(new { error = "Unknown page." });
            var tiles = dashboard.Page(name, pages);
            var keys = tiles.Select((t, i) => new
            {
                i,
                pos = Layout.Pos(i),
                empty = t == Tile.Empty,
                sig = t.GetHashCode().ToString(),
                title = t.ParentProject.Length == 0 ? t.Title : $"{t.Title} · {t.ParentProject}",
                // Editor-only changes to busy time should not trigger extra USB writes.
                shows = t.Kind == "sys" ? dashboard.Cpu.Description : t.Shows,
                press = t.Press,
                canPress = t.Action != null,
                eq = t.Kind == "eq" ? new { first = t.A, bars = t.B, row = t.C, rows = t.D } : null,
                def = name == "live" ? null : pages[name].GetValueOrDefault(Layout.Pos(i))
            });
            return Results.Json(new { name, editable = name != "live", device = layout.Current, connected = dashboard.Connected, status = dashboard.DeviceStatus, keys }, Layout.Json);
        });
        app.MapGet("/api/tile", (string name, int i) =>
        {
            var pages = layout.Snapshot;
            if (!Layout.Has(pages, name) || i is < 0 or >= 32) return Results.NotFound();
            return Results.Bytes(Renderer.Encode(dashboard.Page(name, pages)[i]), "image/png");
        });
        foreach (string op in new[] { "press", "show", "key", "newpage", "reset" })
        {
            app.MapPost("/api/" + op, async (HttpContext context) =>
            {
                var body = await context.Request.ReadFromJsonAsync<JsonElement>();
                var req = body.Deserialize<Request>(Layout.Json) ?? throw new ArgumentException("Invalid request.");
                switch (op)
                {
                    case "press":
                        if (req.i is < 0 or >= 32 || !Layout.Has(layout.Snapshot, req.name)) throw new ArgumentException("Invalid key.");
                        if (dashboard.Page(req.name)[req.i].Action is { } action) actions.Dispatch(action);
                        break;
                    case "show": layout.Show(req.name); break;
                    case "key" when !body.TryGetProperty("def", out _): throw new ArgumentException("Specify a button or null.");
                    default: layout.Update(op, req.name, req.pos, req.def); break;
                }
                return Results.Ok(new { ok = true, device = layout.Current });
            });
        }
        return app;
    }
}
