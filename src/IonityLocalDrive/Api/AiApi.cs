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

        g.MapGet("/duplicates", (AiService ai, string? path) =>
        {
            try { return Results.Ok(new { groups = ai.FindDuplicates(path) }); }
            catch (UnauthorizedAccessException e) { return Results.BadRequest(new { error = e.Message }); }
        });

        g.MapGet("/tags", (AiService ai, string? path) =>
        {
            try { return Results.Ok(new { tags = ai.AutoTag(path) }); }
            catch (UnauthorizedAccessException e) { return Results.BadRequest(new { error = e.Message }); }
        });

        g.MapGet("/insights", (AiService ai) => Results.Ok(ai.Insights()));

        g.MapGet("/scan-secrets", (AiService ai, string? path) =>
        {
            try { return Results.Ok(new { findings = ai.ScanSecrets(path) }); }
            catch (UnauthorizedAccessException e) { return Results.BadRequest(new { error = e.Message }); }
        });

        g.MapGet("/organize/plan", (AiService ai, string? path) =>
        {
            try { return Results.Ok(new { plan = ai.OrganizePlan(path) }); }
            catch (UnauthorizedAccessException e) { return Results.BadRequest(new { error = e.Message }); }
        });

        g.MapPost("/organize/apply", (AiService ai, [FromBody] ScopeBody body) =>
        {
            try { return Results.Ok(new { moved = ai.ApplyOrganize(body.Path) }); }
            catch (UnauthorizedAccessException e) { return Results.BadRequest(new { error = e.Message }); }
        });

        g.MapGet("/summarize", (AiService ai, string path) =>
        {
            try { return Results.Ok(ai.Summarize(path)); }
            catch (FileNotFoundException) { return Results.NotFound(new { error = "File not found." }); }
            catch (UnauthorizedAccessException e) { return Results.BadRequest(new { error = e.Message }); }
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
