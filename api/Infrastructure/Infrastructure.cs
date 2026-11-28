using System.Security.Claims;
using System.Text.Json;
using Dapper;
using Npgsql;

namespace Sotokoi.Api.Infrastructure;

/// <summary>
/// An error the user should see, e.g. "Current reading is lower than the previous reading".
/// The middleware turns it into an HTTP response with the given status code.
/// </summary>
public class AppException(int status, string message) : Exception(message)
{
    public int Status { get; } = status;

    public static AppException BadRequest(string message) => new(400, message);
    public static AppException NotFound(string message) => new(404, message);
    public static AppException Forbidden(string message) => new(403, message);
    public static AppException Conflict(string message) => new(409, message);
}

/// <summary>Returns every error as JSON: { "error": "message" }.</summary>
public class ErrorHandlingMiddleware(RequestDelegate next, ILogger<ErrorHandlingMiddleware> log)
{
    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            await next(context);
        }
        catch (AppException ex)
        {
            await Write(context, ex.Status, ex.Message);
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.RaiseException
                                        || ex.SqlState == PostgresErrorCodes.CheckViolation)
        {
            // Messages raised by the database rules, e.g. "Tap IDs cannot be changed"
            await Write(context, 400, ex.MessageText);
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            await Write(context, 409, "This record already exists.");
        }
        catch (Exception ex)
        {
            log.LogError(ex, "Unhandled error");
            await Write(context, 500, "Something went wrong. Please try again.");
        }
    }

    private static Task Write(HttpContext context, int status, string message)
    {
        context.Response.StatusCode = status;
        context.Response.ContentType = "application/json";
        return context.Response.WriteAsync(JsonSerializer.Serialize(new { error = message }));
    }
}

/// <summary>Who is calling the API, taken from their login token.</summary>
public class CurrentUser(IHttpContextAccessor accessor)
{
    private ClaimsPrincipal User => accessor.HttpContext?.User ?? new ClaimsPrincipal();

    public int Id => int.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)
                               ?? throw AppException.Forbidden("Not logged in."));
    public string Role => User.FindFirstValue(ClaimTypes.Role) ?? "";
    public bool IsAdmin => Role == "admin";
    public bool IsViewer => Role == "viewer";
}

/// <summary>
/// Which Kabilos the current user may see. The administrator sees all of them.
/// Members and viewers see only the Kabilos the administrator ticked for them:
/// none ticked means they see nothing at all.
/// </summary>
public record KabiloScope(bool All, string[] Names)
{
    public static async Task<KabiloScope> LoadAsync(NpgsqlConnection conn, CurrentUser user)
    {
        if (user.IsAdmin) return new KabiloScope(true, []);
        var names = (await conn.QueryAsync<string>(
            """
            SELECT k.name FROM user_kabilos uk
            JOIN kabilos k ON k.kabilo_id = uk.kabilo_id
            WHERE uk.user_id = @Id
            """, new { user.Id })).ToArray();
        return new KabiloScope(false, names);
    }

    public bool Allows(string kabiloName) => All || Names.Contains(kabiloName);
}

/// <summary>Writes one row to audit_log for every change.</summary>
public class AuditService
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public Task WriteAsync(NpgsqlConnection conn, NpgsqlTransaction? tx, int? userId,
        string action, string table, string recordId, object? before, object? after)
    {
        return conn.ExecuteAsync(
            """
            INSERT INTO audit_log (user_id, action, table_name, record_id, before_value, after_value)
            VALUES (@userId, @action, @table, @recordId, CAST(@before AS jsonb), CAST(@after AS jsonb))
            """,
            new
            {
                userId, action, table, recordId,
                before = before is null ? null : JsonSerializer.Serialize(before, Json),
                after = after is null ? null : JsonSerializer.Serialize(after, Json)
            }, tx);
    }
}

public static class PeriodText
{
    /// <summary>Checks a billing period looks like 2026-09.</summary>
    public static string Validate(string? period)
    {
        if (period is null || period.Length != 7 || period[4] != '-'
            || !int.TryParse(period[..4], out _) || !int.TryParse(period[5..], out var m) || m is < 1 or > 12)
            throw AppException.BadRequest("Period must look like 2026-09.");
        return period;
    }

    /// <summary>"2026-09" becomes "September 2026".</summary>
    public static string Long(string period) =>
        new DateTime(int.Parse(period[..4]), int.Parse(period[5..]), 1).ToString("MMMM yyyy");

    public static string Current() => DateTime.UtcNow.ToString("yyyy-MM");
}
