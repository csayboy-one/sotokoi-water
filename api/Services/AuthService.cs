using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Dapper;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Npgsql;
using Sotokoi.Api.Infrastructure;
using Sotokoi.Api.Models;

namespace Sotokoi.Api.Services;

/// <summary>
/// Logins, passwords and committee member accounts.
///
/// To log in a member needs three things: phone number, Member ID (made by the database, never changes,
/// never given to anyone else) and password. Five wrong tries lock the account for 15 minutes.
/// </summary>
public class AuthService(NpgsqlDataSource db, IConfiguration config, CurrentUser me, AuditService audit,
    EmailService email, ILogger<AuthService> log, IHostEnvironment env)
{
    private const int MaxFailedLogins = 5;
    private const string LoginFailedMessage =
        "Wrong phone number, Member ID or password. After 5 wrong tries the account is locked for 15 minutes.";

    // Used only to take the same time when the phone number does not exist, so timing gives nothing away.
    private static readonly string DummyHash = BCrypt.Net.BCrypt.HashPassword("not-a-real-password-1");

    private const string UserSelect =
        """
        SELECT u.user_id, u.full_name, u.phone, u.role, u.active, u.can_disconnect,
               u.must_change_password, u.password_hash, u.email, u.member_code, u.failed_logins,
               u.suspended_at, u.suspended_reason, u.can_view_reports, u.can_download_collections,
               (u.locked_until IS NOT NULL AND u.locked_until > now()) AS is_locked,
               COALESCE(array_agg(uk.kabilo_id) FILTER (WHERE uk.kabilo_id IS NOT NULL), '{}') AS kabilo_ids
        FROM users u
        LEFT JOIN user_kabilos uk ON uk.user_id = u.user_id
        """;

    // ------------------------------------------------------------------
    // Login
    // ------------------------------------------------------------------
    public async Task<LoginResponse> LoginAsync(LoginRequest req)
    {
        var phone = (req.Phone ?? "").Trim();
        var memberCode = (req.MemberId ?? "").Trim().ToUpperInvariant();
        await using var conn = await db.OpenConnectionAsync();
        var user = await conn.QuerySingleOrDefaultAsync<UserRow>(
            UserSelect + " WHERE u.phone = @phone GROUP BY u.user_id", new { phone });

        // The same message for every kind of failure: unknown number, wrong Member ID, wrong password, locked account.
        if (user is null)
        {
            BCrypt.Net.BCrypt.Verify(req.Password ?? "", DummyHash);
            throw new AppException(401, LoginFailedMessage);
        }

        // The 15 minutes are over: start counting again
        if (user.FailedLogins >= MaxFailedLogins && !user.IsLocked)
            await conn.ExecuteAsync("UPDATE users SET failed_logins = 0, locked_until = NULL WHERE user_id = @UserId",
                new { user.UserId });
        if (user.IsLocked) throw new AppException(401, LoginFailedMessage);

        var passwordOk = user.PasswordHash is not null && BCrypt.Net.BCrypt.Verify(req.Password ?? "", user.PasswordHash);
        var codeOk = string.Equals(user.MemberCode, memberCode, StringComparison.Ordinal);
        if (!passwordOk || !codeOk)
        {
            await conn.ExecuteAsync(
                """
                UPDATE users SET failed_logins = failed_logins + 1,
                       locked_until = CASE WHEN failed_logins + 1 >= @max THEN now() + interval '15 minutes' ELSE locked_until END
                WHERE user_id = @UserId
                """, new { max = MaxFailedLogins, user.UserId });
            throw new AppException(401, LoginFailedMessage);
        }

        // Correct phone, Member ID and password, but the account is switched off.
        // Only someone who knows all three is told why, so the message gives nothing away to a guesser.
        if (!user.Active)
            throw new AppException(401, user.SuspendedAt is not null
                ? "This account is suspended. Please contact the committee administrator."
                : LoginFailedMessage);

        if (user.FailedLogins > 0)
            await conn.ExecuteAsync("UPDATE users SET failed_logins = 0, locked_until = NULL WHERE user_id = @UserId",
                new { user.UserId });
        return ToResponse(user);
    }

    private LoginResponse ToResponse(UserRow user) => new()
    {
        Token = CreateToken(user),
        UserId = user.UserId,
        FullName = user.FullName,
        Role = user.Role,
        CanDisconnect = user.CanDisconnect || user.Role == "admin",
        CanViewReports = user.CanViewReports || user.Role == "admin",
        CanDownloadCollections = user.CanDownloadCollections || user.Role == "admin",
        MustChangePassword = user.MustChangePassword,
        MemberCode = user.MemberCode
    };

    private string CreateToken(UserRow user)
    {
        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(config["Jwt:Key"]!));
        var hours = config.GetValue("Jwt:HoursValid", 12);
        var descriptor = new SecurityTokenDescriptor
        {
            Subject = new ClaimsIdentity(new[]
            {
                new Claim(ClaimTypes.NameIdentifier, user.UserId.ToString()),
                new Claim(ClaimTypes.Name, user.FullName),
                new Claim(ClaimTypes.Role, user.Role)
            }),
            Expires = DateTime.UtcNow.AddHours(hours),
            SigningCredentials = new SigningCredentials(key, SecurityAlgorithms.HmacSha256)
        };
        return new JsonWebTokenHandler().CreateToken(descriptor);
    }

    /// <summary>Who is logged in (the app uses this to show the Member ID).</summary>
    public async Task<object> MeAsync()
    {
        await using var conn = await db.OpenConnectionAsync();
        var user = await conn.QuerySingleOrDefaultAsync<UserRow>(
            UserSelect + " WHERE u.user_id = @Id GROUP BY u.user_id", new { me.Id })
            ?? throw AppException.NotFound("User not found.");
        return new
        {
            userId = user.UserId, fullName = user.FullName, role = user.Role, memberCode = user.MemberCode,
            canDisconnect = user.CanDisconnect || user.Role == "admin",
            canViewReports = user.CanViewReports || user.Role == "admin",
            canDownloadCollections = user.CanDownloadCollections || user.Role == "admin"
        };
    }

    /// <summary>Creates the very first administrator. Refuses once any user exists.</summary>
    public async Task<LoginResponse> CreateFirstAdminAsync(FirstAdminRequest req)
    {
        CheckStrongPassword(req.Password, req.Phone);
        if (string.IsNullOrWhiteSpace(req.FullName) || string.IsNullOrWhiteSpace(req.Phone))
            throw AppException.BadRequest("Enter your name and phone number.");
        var adminEmail = req.Email?.Trim() ?? "";
        if (adminEmail.Length == 0 || !adminEmail.Contains('@'))
            throw AppException.BadRequest("Enter your email address. If you forget your password, the reset link is sent there.");

        string memberCode;
        await using (var conn = await db.OpenConnectionAsync())
        await using (var tx = await conn.BeginTransactionAsync())
        {
            // Lock the table so two people can't both become "first" at the same moment.
            await conn.ExecuteAsync("LOCK TABLE users IN EXCLUSIVE MODE", transaction: tx);
            if (await conn.ExecuteScalarAsync<int>("SELECT count(*)::int FROM users", transaction: tx) > 0)
                throw AppException.Conflict("An administrator already exists. Ask them to create your account.");

            var id = await conn.ExecuteScalarAsync<int>(
                """
                INSERT INTO users (full_name, phone, role, password_hash, can_disconnect, must_change_password, email)
                VALUES (@FullName, @Phone, 'admin', @Hash, TRUE, FALSE, @adminEmail)
                RETURNING user_id
                """, new { FullName = req.FullName.Trim(), Phone = req.Phone.Trim(), Hash = BCrypt.Net.BCrypt.HashPassword(req.Password), adminEmail }, tx);
            memberCode = await conn.ExecuteScalarAsync<string>(
                "SELECT member_code FROM users WHERE user_id = @id", new { id }, tx) ?? "";
            await audit.WriteAsync(conn, tx, id, "insert", "users", id.ToString(), null,
                new { req.FullName, req.Phone, Role = "admin", memberCode });
            await tx.CommitAsync();
        }

        return await LoginAsync(new LoginRequest(req.Phone, memberCode, req.Password));
    }

    // ------------------------------------------------------------------
    // Passwords
    // ------------------------------------------------------------------
    public async Task ChangePasswordAsync(ChangePasswordRequest req)
    {
        await using var conn = await db.OpenConnectionAsync();
        var row = await conn.QuerySingleOrDefaultAsync<(string? Hash, string Phone, bool Found)>(
            "SELECT password_hash, phone, TRUE FROM users WHERE user_id = @Id", new { me.Id });
        if (!row.Found || row.Hash is null || !BCrypt.Net.BCrypt.Verify(req.CurrentPassword ?? "", row.Hash))
            throw AppException.BadRequest("Your current password is not correct.");
        CheckStrongPassword(req.NewPassword, row.Phone);
        if (req.NewPassword == req.CurrentPassword)
            throw AppException.BadRequest("Choose a new password that is different from the old one.");

        await conn.ExecuteAsync(
            "UPDATE users SET password_hash = @Hash, must_change_password = FALSE WHERE user_id = @Id",
            new { Hash = BCrypt.Net.BCrypt.HashPassword(req.NewPassword), me.Id });
        await audit.WriteAsync(conn, null, me.Id, "update", "users", me.Id.ToString(), null,
            new { PasswordChanged = true });
    }

    /// <summary>
    /// "Forgot password". Always finishes the same way, whether or not the number belongs to a member.
    /// The administrator sees the request; if the member has an email address and the site address is set,
    /// a one-time link (valid 30 minutes) is emailed as well.
    /// </summary>
    public async Task ForgotPasswordAsync(ForgotPasswordRequest req)
    {
        var phone = (req.Phone ?? "").Trim();
        if (phone == "") return;
        await using var conn = await db.OpenConnectionAsync();
        var user = await conn.QuerySingleOrDefaultAsync<(int UserId, string FullName, string? Email, string Role, bool Found)>(
            "SELECT user_id, full_name, email, role, TRUE FROM users WHERE phone = @phone AND active", new { phone });
        if (!user.Found) return;

        // at most 3 requests an hour for one member
        var recent = await conn.ExecuteScalarAsync<int>(
            "SELECT count(*)::int FROM password_resets WHERE user_id = @UserId AND requested_at > now() - interval '1 hour'",
            new { user.UserId });
        if (recent >= 3) return;

        var publicUrl = config["App:PublicUrl"]?.Trim().TrimEnd('/');
        if (string.IsNullOrWhiteSpace(publicUrl)) publicUrl = await email.AppUrlAsync();
        if (string.IsNullOrWhiteSpace(publicUrl) && env.IsDevelopment()) publicUrl = "http://localhost:5173";
        var isAdmin = user.Role == "admin";
        var canEmail = !string.IsNullOrWhiteSpace(user.Email) && !string.IsNullOrWhiteSpace(publicUrl);
        string? token = null, hash = null;
        if (canEmail)
        {
            token = Base64Url(RandomNumberGenerator.GetBytes(32));
            hash = HashToken(token);
        }

        await conn.ExecuteAsync(
            """
            INSERT INTO password_resets (user_id, token_hash, expires_at)
            VALUES (@UserId, @hash, CASE WHEN @canEmail THEN now() + interval '30 minutes' ELSE NULL END)
            """, new { user.UserId, hash, canEmail });
        await audit.WriteAsync(conn, null, user.UserId, "reset_requested", "users", user.UserId.ToString(), null,
            new { emailed = canEmail });

        if (!canEmail)
        {
            if (isAdmin) log.LogWarning("An administrator asked to reset a password but has no email address on file.");
            return;
        }
        try
        {
            var committee = config["Committee:Name"] ?? "Sotokoi Water Collection App";
            await email.SendTextAsync(user.Email!, "Reset your Sotokoi Water Collection App password",
                $"Hello {user.FullName},\n\n" +
                "Someone asked to reset the password for your Sotokoi Water Collection App account.\n" +
                "Open this link within 30 minutes to choose a new password:\n\n" +
                $"{publicUrl}/reset-password?token={token}\n\n" +
                "If you did not ask for this, ignore this email. Your password has not changed.\n" +
                (isAdmin ? "" : "You can also ask the administrator to reset it for you.\n\n") +
                committee, committee);
        }
        catch (Exception ex)
        {
            // Members: the administrator still sees the request, so nothing is lost.
            log.LogWarning(ex, "Could not send the password reset email");
            // On your own computer email is usually not set up yet: show the link in the API window instead.
            if (env.IsDevelopment())
                log.LogWarning("EMAIL NOT SET UP (Development only). Reset link for {Name}: {Url}/reset-password?token={Token}",
                    user.FullName, publicUrl, token);
        }
    }

    /// <summary>The member opened the emailed link and chose a new password.</summary>
    public async Task ResetPasswordWithTokenAsync(ResetPasswordRequest req)
    {
        var token = (req.Token ?? "").Trim();
        if (token == "") throw AppException.BadRequest("This reset link is not valid or has expired. Ask for a new one.");

        await using var conn = await db.OpenConnectionAsync();
        await using var tx = await conn.BeginTransactionAsync();
        var row = await conn.QuerySingleOrDefaultAsync<(int ResetId, int UserId, string Phone, bool Found)>(
            """
            SELECT r.reset_id, r.user_id, u.phone, TRUE
            FROM password_resets r JOIN users u ON u.user_id = r.user_id
            WHERE r.token_hash = @hash AND r.used_at IS NULL AND r.handled_at IS NULL
              AND r.expires_at > now() AND u.active
            FOR UPDATE OF r
            """, new { hash = HashToken(token) }, tx);
        if (!row.Found)
            throw AppException.BadRequest("This reset link is not valid or has expired. Ask for a new one.");
        CheckStrongPassword(req.NewPassword, row.Phone);

        await conn.ExecuteAsync(
            """
            UPDATE users SET password_hash = @Hash, must_change_password = FALSE,
                   failed_logins = 0, locked_until = NULL
            WHERE user_id = @UserId
            """, new { Hash = BCrypt.Net.BCrypt.HashPassword(req.NewPassword), row.UserId }, tx);
        // closes this request and any other open ones for the same member
        await conn.ExecuteAsync(
            """
            UPDATE password_resets SET handled_at = now(), used_at = CASE WHEN reset_id = @ResetId THEN now() ELSE used_at END
            WHERE user_id = @UserId AND handled_at IS NULL
            """, new { row.ResetId, row.UserId }, tx);
        await audit.WriteAsync(conn, tx, row.UserId, "reset_password", "users", row.UserId.ToString(), null,
            new { by = "emailed link" });
        await tx.CommitAsync();
    }

    public async Task<IEnumerable<ResetRequestRow>> ListResetRequestsAsync()
    {
        await using var conn = await db.OpenConnectionAsync();
        return await conn.QueryAsync<ResetRequestRow>(
            """
            SELECT r.reset_id, r.user_id, u.full_name, u.phone, u.member_code, r.requested_at,
                   (r.token_hash IS NOT NULL) AS emailed
            FROM password_resets r JOIN users u ON u.user_id = r.user_id
            WHERE r.handled_at IS NULL AND u.active AND u.role <> 'admin'   -- administrators reset by email only
            ORDER BY r.requested_at
            """);
    }

    /// <summary>Administrator: sets a new random temporary password and returns it once. The member must change it at login.</summary>
    public async Task<string> AdminResetPasswordAsync(int userId)
    {
        if (userId == me.Id)
            throw AppException.BadRequest("Use Change my password for your own account.");
        var temporary = NewTemporaryPassword();
        await using var conn = await db.OpenConnectionAsync();
        await using var tx = await conn.BeginTransactionAsync();
        var targetRole = await conn.ExecuteScalarAsync<string?>(
            "SELECT role FROM users WHERE user_id = @userId AND active", new { userId }, tx);
        if (targetRole == "admin")
            throw AppException.BadRequest("An administrator can only reset their own password, by email. Use Forgot password on the login page.");
        var changed = await conn.ExecuteAsync(
            """
            UPDATE users SET password_hash = @hash, must_change_password = TRUE, failed_logins = 0, locked_until = NULL
            WHERE user_id = @userId AND active
            """, new { hash = BCrypt.Net.BCrypt.HashPassword(temporary), userId }, tx);
        if (changed == 0) throw AppException.NotFound("Member not found, or not active.");
        await conn.ExecuteAsync(
            "UPDATE password_resets SET handled_at = now(), handled_by = @Id WHERE user_id = @userId AND handled_at IS NULL",
            new { me.Id, userId }, tx);
        await audit.WriteAsync(conn, tx, me.Id, "reset_password", "users", userId.ToString(), null,
            new { by = "administrator" });
        await tx.CommitAsync();
        return temporary;
    }

    // ------------------------------------------------------------------
    // Members
    // ------------------------------------------------------------------
    public async Task<IEnumerable<PhoneChangeRow>> PhoneHistoryAsync(int userId)
    {
        await using var conn = await db.OpenConnectionAsync();
        return await conn.QueryAsync<PhoneChangeRow>(
            """
            SELECT c.old_phone, c.new_phone, c.reason, a.full_name AS changed_by, c.changed_at
            FROM user_phone_changes c JOIN users a ON a.user_id = c.changed_by
            WHERE c.user_id = @userId ORDER BY c.changed_at DESC
            """, new { userId });
    }

    public async Task<IEnumerable<UserRow>> ListUsersAsync()
    {
        await using var conn = await db.OpenConnectionAsync();
        var users = await conn.QueryAsync<UserRow>(UserSelect + " GROUP BY u.user_id ORDER BY u.full_name");
        foreach (var u in users) u.PasswordHash = null;    // never send hashes to the browser
        return users;
    }

    /// <summary>Creates (id = null) or updates a committee member. Admin only. Returns the Member ID.</summary>
    public async Task<(int UserId, string MemberCode)> SaveUserAsync(int? id, SaveUserRequest req)
    {
        if (req.Role is not ("admin" or "member" or "viewer"))
            throw AppException.BadRequest("Role must be admin, member or viewer.");
        if (id is null && string.IsNullOrWhiteSpace(req.NewPassword))
            throw AppException.BadRequest("A new user needs a temporary password.");
        if (!string.IsNullOrWhiteSpace(req.NewPassword)) CheckTemporaryPassword(req.NewPassword);
        if (!string.IsNullOrWhiteSpace(req.Email) && !req.Email.Contains('@'))
            throw AppException.BadRequest("That email address does not look right.");
        if (req.Role == "admin" && string.IsNullOrWhiteSpace(req.Email))
            throw AppException.BadRequest("An administrator needs an email address. Password resets for administrators are sent there.");
        if (id == me.Id && req.Role != "admin")
            throw AppException.BadRequest("You can't remove your own administrator access.");

        await using var conn = await db.OpenConnectionAsync();
        await using var tx = await conn.BeginTransactionAsync();
        var hash = string.IsNullOrWhiteSpace(req.NewPassword) ? null : BCrypt.Net.BCrypt.HashPassword(req.NewPassword);
        var emailAddress = req.Email?.Trim();
        // Administrators can do everything already; the two privileges are for members and viewers
        var viewReports = req.Role != "admin" && req.CanViewReports;
        var download = req.Role != "admin" && req.CanDownloadCollections;

        int userId;
        if (id is null)
        {
            userId = await conn.ExecuteScalarAsync<int>(
                """
                INSERT INTO users (full_name, phone, role, active, can_disconnect, password_hash, must_change_password, email,
                                   can_view_reports, can_download_collections)
                VALUES (@FullName, @Phone, @Role, TRUE, @CanDisconnect, @Hash, TRUE, NULLIF(@emailAddress, ''),
                        @viewReports, @download)
                RETURNING user_id
                """, new { req.FullName, req.Phone, req.Role, req.Active, req.CanDisconnect, Hash = hash, emailAddress, viewReports, download }, tx);
        }
        else
        {
            userId = id.Value;
            // A new phone number needs a reason, and is kept in a history (lost or changed SIM cards are common)
            var oldPhone = await conn.ExecuteScalarAsync<string?>("SELECT phone FROM users WHERE user_id = @userId", new { userId }, tx)
                ?? throw AppException.NotFound("User not found.");
            if (!string.Equals(oldPhone, req.Phone.Trim(), StringComparison.Ordinal))
            {
                var why = req.PhoneChangeReason?.Trim() ?? "";
                if (why.Length < 3)
                    throw AppException.BadRequest("Please give a reason for changing the phone number (for example: lost phone, new SIM).");
                await conn.ExecuteAsync(
                    "INSERT INTO user_phone_changes (user_id, old_phone, new_phone, reason, changed_by) VALUES (@userId, @oldPhone, @newPhone, @why, @by)",
                    new { userId, oldPhone, newPhone = req.Phone.Trim(), why, by = me.Id }, tx);
                await audit.WriteAsync(conn, tx, me.Id, "phone_changed", "users", userId.ToString(), null,
                    new { oldPhone, newPhone = req.Phone.Trim(), reason = why });
            }
            var changed = await conn.ExecuteAsync(
                """
                UPDATE users SET full_name = @FullName, phone = @Phone, role = @Role,
                       can_disconnect = @CanDisconnect, email = NULLIF(@emailAddress, ''),
                       can_view_reports = @viewReports, can_download_collections = @download,
                       password_hash = COALESCE(@Hash, password_hash),
                       must_change_password = CASE WHEN @Hash IS NULL THEN must_change_password ELSE TRUE END,
                       failed_logins = CASE WHEN @Hash IS NULL THEN failed_logins ELSE 0 END,
                       locked_until = CASE WHEN @Hash IS NULL THEN locked_until ELSE NULL END
                WHERE user_id = @userId
                """, new { req.FullName, req.Phone, req.Role, req.Active, req.CanDisconnect, Hash = hash, emailAddress, userId, viewReports, download }, tx);
            if (changed == 0) throw AppException.NotFound("User not found.");
            await conn.ExecuteAsync("DELETE FROM user_kabilos WHERE user_id = @userId", new { userId }, tx);
        }

        foreach (var kabiloId in req.KabiloIds.Distinct())
            await conn.ExecuteAsync(
                "INSERT INTO user_kabilos (user_id, kabilo_id) VALUES (@userId, @kabiloId)",
                new { userId, kabiloId }, tx);

        var memberCode = await conn.ExecuteScalarAsync<string>(
            "SELECT member_code FROM users WHERE user_id = @userId", new { userId }, tx) ?? "";
        await audit.WriteAsync(conn, tx, me.Id, id is null ? "insert" : "update", "users", userId.ToString(), null,
            new { req.FullName, req.Phone, req.Role, req.CanDisconnect, req.KabiloIds, viewReports, download, memberCode,
                  PasswordReset = hash is not null });
        await tx.CommitAsync();
        return (userId, memberCode);
    }

    /// <summary>Stops a member from using the system, straight away. Needs a written reason.</summary>
    public async Task SuspendUserAsync(int userId, string? reason)
    {
        reason = reason?.Trim() ?? "";
        if (reason.Length < 10) throw AppException.BadRequest("Write the reason for the suspension (at least 10 characters).");
        if (userId == me.Id) throw AppException.BadRequest("You can't suspend your own account.");
        await using var conn = await db.OpenConnectionAsync();
        await using var tx = await conn.BeginTransactionAsync();
        var role = await conn.ExecuteScalarAsync<string?>(
            "SELECT role FROM users WHERE user_id = @userId AND active FOR UPDATE", new { userId }, tx)
            ?? throw AppException.NotFound("Member not found, or already switched off.");
        if (role == "admin")
        {
            var others = await conn.ExecuteScalarAsync<int>(
                "SELECT count(*)::int FROM users WHERE role = 'admin' AND active AND user_id <> @userId", new { userId }, tx);
            if (others == 0) throw AppException.BadRequest("This is the only active administrator. Make another administrator first.");
        }
        await conn.ExecuteAsync(
            "UPDATE users SET active = FALSE, suspended_at = now(), suspended_by = @By, suspended_reason = @reason WHERE user_id = @userId",
            new { By = me.Id, reason, userId }, tx);
        await audit.WriteAsync(conn, tx, me.Id, "suspend", "users", userId.ToString(), new { Active = true }, new { Active = false, Reason = reason });
        await tx.CommitAsync();
    }

    /// <summary>Lets a suspended member log in again.</summary>
    public async Task ReactivateUserAsync(int userId)
    {
        await using var conn = await db.OpenConnectionAsync();
        await using var tx = await conn.BeginTransactionAsync();
        var changed = await conn.ExecuteAsync(
            """
            UPDATE users SET active = TRUE, suspended_at = NULL, suspended_by = NULL, suspended_reason = NULL,
                   failed_logins = 0, locked_until = NULL
            WHERE user_id = @userId AND suspended_at IS NOT NULL
            """, new { userId }, tx);
        if (changed == 0) throw AppException.NotFound("That member is not suspended.");
        await audit.WriteAsync(conn, tx, me.Id, "reactivate", "users", userId.ToString(), new { Active = false }, new { Active = true });
        await tx.CommitAsync();
    }

    /// <summary>True if the current user may record disconnections and reconnections.</summary>
    public async Task<bool> CanDisconnectAsync(NpgsqlConnection conn)
    {
        if (me.IsAdmin) return true;
        return await conn.ExecuteScalarAsync<bool>(
            "SELECT can_disconnect FROM users WHERE user_id = @Id AND active", new { me.Id });
    }

    // ------------------------------------------------------------------
    // Password rules and helpers
    // ------------------------------------------------------------------
    /// <summary>The rule for a password a member chooses: 8+ characters with letters and numbers.</summary>
    internal static void CheckStrongPassword(string? password, string? phone = null)
    {
        var p = password ?? "";
        if (p.Length < 8 || !p.Any(char.IsLetter) || !p.Any(char.IsDigit))
            throw AppException.BadRequest("Choose a password of at least 8 characters with both letters and numbers.");
        if (!string.IsNullOrWhiteSpace(phone) && p.Contains(phone.Trim()))
            throw AppException.BadRequest("Your password can't contain your phone number.");
        if (p.Contains("password", StringComparison.OrdinalIgnoreCase))
            throw AppException.BadRequest("Choose a password that doesn't contain the word 'password'.");
    }

    /// <summary>A temporary password typed by the administrator only needs 8 characters; the member replaces it at first login.</summary>
    private static void CheckTemporaryPassword(string password)
    {
        if (string.IsNullOrWhiteSpace(password) || password.Length < 8)
            throw AppException.BadRequest("A temporary password must be at least 8 characters.");
    }

    /// <summary>10 random characters, always with letters and numbers, no look-alike characters.</summary>
    private static string NewTemporaryPassword()
    {
        const string letters = "ABCDEFGHJKMNPQRSTUVWXYZabcdefghjkmnpqrstuvwxyz";
        const string digits = "23456789";
        const string all = letters + digits;
        var chars = new char[10];
        chars[0] = letters[RandomNumberGenerator.GetInt32(letters.Length)];
        chars[1] = digits[RandomNumberGenerator.GetInt32(digits.Length)];
        for (var i = 2; i < chars.Length; i++) chars[i] = all[RandomNumberGenerator.GetInt32(all.Length)];
        // shuffle so the letter and the digit are not always first
        for (var i = chars.Length - 1; i > 0; i--)
        {
            var j = RandomNumberGenerator.GetInt32(i + 1);
            (chars[i], chars[j]) = (chars[j], chars[i]);
        }
        return new string(chars);
    }

    private static string HashToken(string token) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token))).ToLowerInvariant();

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
