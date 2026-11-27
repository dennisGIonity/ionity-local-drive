using IonityLocalDrive.Services;
using Microsoft.AspNetCore.Mvc;

namespace IonityLocalDrive.Api;

public static class AiApi
{
    public static void MapAiApi(this WebApplication app)
    {
        var g = app.MapGroup("/api/ai");

        g.MapGet("/status", (AiService ai, AppConfig cfg) =>
            Results.Ok(new { llm = ai.LlmConfigured, endpoint = ai.LlmConfigured ? cfg.AiEndpoint : null, model = cfg.AiModel }));

        g.MapGet("/duplicates", async (AiService ai, string? path, CancellationToken ct) =>
        {
            try { return Results.Ok(new { groups = await ai.FindDuplicatesAsync(path, ct) }); }
            catch (UnauthorizedAccessException e) { return Results.BadRequest(new { error = e.Message }); }
            catch (IOException e) { return Results.BadRequest(new { error = e.Message }); }
        });

        g.MapGet("/tags", async (AiService ai, string? path, CancellationToken ct) =>
        {
            try { return Results.Ok(new { tags = await ai.AutoTagAsync(path, ct) }); }
            catch (UnauthorizedAccessException e) { return Results.BadRequest(new { error = e.Message }); }
            catch (IOException e) { return Results.BadRequest(new { error = e.Message }); }
        });

        g.MapGet("/insights", async (AiService ai, CancellationToken ct) => Results.Ok(await ai.InsightsAsync(ct)));

        g.MapGet("/scan-secrets", async (AiService ai, string? path, CancellationToken ct) =>
        {
            try { return Results.Ok(new { findings = await ai.ScanSecretsAsync(path, ct) }); }
            catch (UnauthorizedAccessException e) { return Results.BadRequest(new { error = e.Message }); }
            catch (IOException e) { return Results.BadRequest(new { error = e.Message }); }
        });

        g.MapGet("/organize/plan", async (AiService ai, string? path, CancellationToken ct) =>
        {
            try { return Results.Ok(new { plan = await ai.OrganizePlanAsync(path, ct) }); }
            catch (UnauthorizedAccessException e) { return Results.BadRequest(new { error = e.Message }); }
            catch (IOException e) { return Results.BadRequest(new { error = e.Message }); }
        });

        g.MapPost("/organize/apply", async (AiService ai, [FromBody] ScopeBody body, CancellationToken ct) =>
        {
            try { return Results.Ok(new { moved = await ai.ApplyOrganizeAsync(body.Path, ct) }); }
            catch (UnauthorizedAccessException e) { return Results.BadRequest(new { error = e.Message }); }
            catch (IOException e) { return Results.BadRequest(new { error = e.Message }); }
        });

        g.MapGet("/summarize", async (AiService ai, string path, CancellationToken ct) =>
        {
            try { return Results.Ok(await ai.SummarizeAsync(path, ct: ct)); }
            catch (FileNotFoundException) { return Results.NotFound(new { error = "File not found." }); }
            catch (UnauthorizedAccessException e) { return Results.BadRequest(new { error = e.Message }); }
            catch (IOException e) { return Results.BadRequest(new { error = e.Message }); }
        });

        g.MapPost("/ask", async ([FromBody] AskBody body, AiService ai, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(body.Question)) return Results.BadRequest(new { error = "Empty question" });
            var answer = await ai.AskAsync(body.Question, body.Path, ct);
            return Results.Ok(new { answer });
        });
    }

    public record AskBody(string Question, string? Path);
    public record ScopeBody(string? Path);
}
