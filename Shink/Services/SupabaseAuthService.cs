using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Options;
using Supabase.Gotrue;

namespace Shink.Services;

public sealed class SupabaseAuthService(
    HttpClient httpClient,
    IOptions<SupabaseOptions> supabaseOptions,
    IWordPressMigrationService wordPressMigrationService,
    WordPressPasswordVerifier wordPressPasswordVerifier,
    ILogger<SupabaseAuthService> logger) : ISupabaseAuthService
{
    private readonly HttpClient _httpClient = httpClient;
    private readonly SupabaseOptions _options = supabaseOptions.Value;
    private readonly IWordPressMigrationService _wordPressMigrationService = wordPressMigrationService;
    private readonly WordPressPasswordVerifier _wordPressPasswordVerifier = wordPressPasswordVerifier;
    private readonly ILogger<SupabaseAuthService> _logger = logger;

    public async Task<SupabaseSignInResult> SignInWithPasswordAsync(string email, string password, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(email) || string.IsNullOrWhiteSpace(password))
        {
            return SupabaseSignInResult.Failure("Vul asseblief jou e-pos en wagwoord in.");
        }

        if (!TryBuildTokenEndpoint(out var tokenEndpoint))
        {
            return SupabaseSignInResult.Failure("Supabase is nog nie opgestel nie. Stel asseblief die Supabase URL en publishable key op.", "auth_not_configured");
        }

        var signInResult = await ExecuteAuthRequestAsync(
            tokenEndpoint,
            new SupabasePasswordSignInRequest(email, password),
            failureFallbackMessage: "Kon nie in teken nie. Kontroleer jou e-pos en wagwoord en probeer weer.",
            requestActionName: "sign-in",
            cancellationToken);
        // Older auth servers may return a generic credential rejection. An outage or throttle
        // should go straight back to the caller without a second lookup in the same service.
        if (signInResult.IsSuccess || signInResult.DiagnosticReason is not ("invalid_credentials" or "auth_rejected"))
        {
            return signInResult;
        }

        var importedUser = await _wordPressMigrationService.GetImportedUserByEmailAsync(email, cancellationToken);
        if (importedUser is null ||
            string.IsNullOrWhiteSpace(importedUser.PasswordHash) ||
            !_wordPressPasswordVerifier.Verify(password, importedUser.PasswordHash))
        {
            return signInResult;
        }

        var importedDisplayName = importedUser.DisplayName;
        if (string.IsNullOrWhiteSpace(importedDisplayName))
        {
            importedDisplayName = $"{importedUser.FirstName} {importedUser.LastName}".Trim();
        }

        var signUpMetadata = new SupabasePasswordSignUpMetadata(
            FirstName: importedUser.FirstName,
            LastName: importedUser.LastName,
            DisplayName: string.IsNullOrWhiteSpace(importedDisplayName) ? null : importedDisplayName,
            FullName: string.IsNullOrWhiteSpace(importedDisplayName) ? null : importedDisplayName,
            MobileNumber: importedUser.MobileNumber);

        var adminCreateResult = await TryCreateConfirmedUserWithAdminApiAsync(
            importedUser.Email,
            password,
            signUpMetadata,
            cancellationToken);
        if (!adminCreateResult.IsSuccess)
        {
            return IndicatesExistingAuthUser(adminCreateResult.ErrorMessage)
                ? signInResult
                : adminCreateResult;
        }

        var migratedSignInResult = await ExecuteAuthRequestAsync(
            tokenEndpoint,
            new SupabasePasswordSignInRequest(importedUser.Email, password),
            failureFallbackMessage: "Kon nie in teken nie. Kontroleer jou e-pos en wagwoord en probeer weer.",
            requestActionName: "sign-in-after-wordpress-migration",
            cancellationToken);
        if (migratedSignInResult.IsSuccess)
        {
            await _wordPressMigrationService.MarkPasswordMigratedAsync(importedUser.WordPressUserId, cancellationToken);
        }

        return migratedSignInResult;
    }

    public async Task<SupabaseSignInResult> SignUpWithPasswordAsync(
        string email,
        string password,
        SignUpProfileData? profileData = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(email) || string.IsNullOrWhiteSpace(password))
        {
            return SupabaseSignInResult.Failure("Vul asseblief jou e-pos en wagwoord in.");
        }

        if (!TryBuildSignupEndpoint(out var signupEndpoint))
        {
            return SupabaseSignInResult.Failure("Supabase is nog nie opgestel nie. Stel asseblief die Supabase URL en publishable key op.");
        }

        var normalizedDisplayName = profileData?.DisplayName?.Trim();
        if (string.IsNullOrWhiteSpace(normalizedDisplayName))
        {
            var firstName = profileData?.FirstName?.Trim();
            var lastName = profileData?.LastName?.Trim();
            normalizedDisplayName = $"{firstName} {lastName}".Trim();
        }

        var signUpMetadata = profileData is null
            ? null
            : new SupabasePasswordSignUpMetadata(
                FirstName: profileData.FirstName?.Trim(),
                LastName: profileData.LastName?.Trim(),
                DisplayName: string.IsNullOrWhiteSpace(normalizedDisplayName) ? null : normalizedDisplayName,
                FullName: string.IsNullOrWhiteSpace(normalizedDisplayName) ? null : normalizedDisplayName,
                MobileNumber: profileData.MobileNumber?.Trim(),
                ReferralCode: ReferralCodeRules.Normalize(profileData.ReferralCode));

        if (TryBuildAdminUsersEndpoint(out _))
        {
            return await TryCreateConfirmedUserWithAdminApiAsync(
                email,
                password,
                signUpMetadata,
                cancellationToken);
        }

        var signupResult = await ExecuteAuthRequestAsync(
            signupEndpoint,
            new SupabasePasswordSignUpRequest(email, password, signUpMetadata),
            failureFallbackMessage: "Kon nie nou registreer nie. Probeer asseblief weer.",
            requestActionName: "sign-up",
            cancellationToken);
        if (!signupResult.IsSuccess)
        {
            if (ShouldFallbackToAdminCreateUser(signupResult.ErrorMessage))
            {
                var adminCreateResult = await TryCreateConfirmedUserWithAdminApiAsync(
                    email,
                    password,
                    signUpMetadata,
                    cancellationToken);

                if (adminCreateResult.IsSuccess)
                {
                    return adminCreateResult;
                }
            }

            return signupResult;
        }

        return SupabaseSignInResult.Success(signupResult.UserEmail ?? email);
    }

    public async Task<SupabaseSignInResult> CreateConfirmedUserWithPasswordAsync(
        string email,
        string password,
        SignUpProfileData? profileData = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(email) || string.IsNullOrWhiteSpace(password))
        {
            return SupabaseSignInResult.Failure("Vul asseblief die intekenaar se e-pos en wagwoord in.");
        }

        var normalizedDisplayName = profileData?.DisplayName?.Trim();
        if (string.IsNullOrWhiteSpace(normalizedDisplayName))
        {
            var firstName = profileData?.FirstName?.Trim();
            var lastName = profileData?.LastName?.Trim();
            normalizedDisplayName = $"{firstName} {lastName}".Trim();
        }

        var signUpMetadata = profileData is null
            ? null
            : new SupabasePasswordSignUpMetadata(
                FirstName: profileData.FirstName?.Trim(),
                LastName: profileData.LastName?.Trim(),
                DisplayName: string.IsNullOrWhiteSpace(normalizedDisplayName) ? null : normalizedDisplayName,
                FullName: string.IsNullOrWhiteSpace(normalizedDisplayName) ? null : normalizedDisplayName,
                MobileNumber: profileData.MobileNumber?.Trim(),
                ReferralCode: ReferralCodeRules.Normalize(profileData.ReferralCode));

        return await TryCreateConfirmedUserWithAdminApiAsync(
            email,
            password,
            signUpMetadata,
            cancellationToken);
    }

    public async Task<SupabasePasswordResetResult> SendPasswordResetEmailAsync(
        string email,
        string redirectTo,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(email))
        {
            return SupabasePasswordResetResult.Failure("Gebruik asseblief 'n geldige e-posadres.");
        }

        if (string.IsNullOrWhiteSpace(redirectTo))
        {
            return SupabasePasswordResetResult.Failure("Kon nie die herstel-skakel voorberei nie. Probeer asseblief weer.");
        }

        if (!TryBuildRecoverEndpoint(out var recoverEndpoint))
        {
            return SupabasePasswordResetResult.Failure("Supabase is nog nie opgestel nie. Stel asseblief die Supabase URL en publishable key op.");
        }

        var importedUserMigration = await TryPrepareImportedWordPressUserPasswordResetAsync(email, cancellationToken);
        if (!importedUserMigration.IsSuccess)
        {
            return SupabasePasswordResetResult.Failure(
                importedUserMigration.ErrorMessage ?? "Kon nie nou die ingevoerde rekening voorberei nie. Probeer asseblief weer.");
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, recoverEndpoint)
        {
            Content = JsonContent.Create(new SupabasePasswordRecoveryRequest(email, redirectTo))
        };
        request.Headers.TryAddWithoutValidation("apikey", _options.PublishableKey);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _options.PublishableKey);

        HttpResponseMessage response;
        try
        {
            response = await _httpClient.SendAsync(request, cancellationToken);
        }
        catch (HttpRequestException exception)
        {
            _logger.LogWarning(exception, "Supabase password recovery request failed.");
            return SupabasePasswordResetResult.Failure("Kon nie nou met Supabase koppel nie. Probeer asseblief weer.");
        }

        using (response)
        {
            var responseBody = await response.Content.ReadAsStringAsync(cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                if (importedUserMigration.WordPressUserId is { } wordpressUserId)
                {
                    await _wordPressMigrationService.MarkPasswordMigratedAsync(wordpressUserId, cancellationToken);
                }

                return SupabasePasswordResetResult.Success();
            }

            var errorMessage = ReadErrorMessage(responseBody) ?? "Kon nie nou 'n herstel-skakel stuur nie. Probeer asseblief weer.";
            _logger.LogInformation(
                "Supabase password recovery rejected: {StatusCode} {Message}",
                (int)response.StatusCode,
                errorMessage);
            return SupabasePasswordResetResult.Failure(errorMessage);
        }
    }

    public async Task<SupabasePasswordRecoveryLinkResult> GeneratePasswordRecoveryLinkAsync(
        string email,
        string redirectTo,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(email))
        {
            return SupabasePasswordRecoveryLinkResult.Failure("Gebruik asseblief 'n geldige e-posadres.");
        }

        if (string.IsNullOrWhiteSpace(redirectTo))
        {
            return SupabasePasswordRecoveryLinkResult.Failure("Kon nie die herstel-skakel voorberei nie. Probeer asseblief weer.");
        }

        if (!TryBuildAdminGenerateLinkEndpoint(out var generateLinkEndpoint))
        {
            _logger.LogWarning("Supabase password recovery link generation skipped because SecretKey or URL is not configured.");
            return SupabasePasswordRecoveryLinkResult.Failure("Supabase SecretKey is nog nie opgestel nie.");
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, generateLinkEndpoint)
        {
            Content = JsonContent.Create(new SupabaseAdminGenerateLinkRequest(
                Type: "recovery",
                Email: email.Trim(),
                RedirectTo: redirectTo.Trim()))
        };
        request.Headers.TryAddWithoutValidation("apikey", _options.SecretKey);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _options.SecretKey);

        try
        {
            using var response = await _httpClient.SendAsync(request, cancellationToken);
            var responseBody = await response.Content.ReadAsStringAsync(cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                var generatedLink = JsonSerializer.Deserialize<SupabaseAdminGenerateLinkResponse>(responseBody);
                if (!string.IsNullOrWhiteSpace(generatedLink?.ActionLink))
                {
                    return SupabasePasswordRecoveryLinkResult.Success(generatedLink.ActionLink);
                }
            }

            var errorMessage = ReadErrorMessage(responseBody) ?? "Kon nie nou 'n herstel-skakel voorberei nie. Probeer asseblief weer.";
            _logger.LogWarning(
                "Supabase password recovery link generation rejected: {StatusCode} {Message}",
                (int)response.StatusCode,
                errorMessage);
            return SupabasePasswordRecoveryLinkResult.Failure(errorMessage);
        }
        catch (HttpRequestException exception)
        {
            _logger.LogWarning(exception, "Supabase password recovery link generation failed.");
            return SupabasePasswordRecoveryLinkResult.Failure("Kon nie nou met Supabase koppel nie. Probeer asseblief weer.");
        }
        catch (JsonException exception)
        {
            _logger.LogWarning(exception, "Supabase password recovery link response could not be read.");
            return SupabasePasswordRecoveryLinkResult.Failure("Kon nie nou die herstel-skakel voorberei nie. Probeer asseblief weer.");
        }
    }

    private async Task<ImportedPasswordResetMigrationResult> TryPrepareImportedWordPressUserPasswordResetAsync(
        string email,
        CancellationToken cancellationToken)
    {
        var importedUser = await _wordPressMigrationService.GetImportedUserByEmailAsync(email, cancellationToken);
        if (importedUser is null || string.IsNullOrWhiteSpace(importedUser.PasswordHash))
        {
            return ImportedPasswordResetMigrationResult.Success(null);
        }

        var adminCreateResult = await TryCreateConfirmedUserWithAdminApiAsync(
            importedUser.Email,
            CreateTemporaryPassword(),
            CreateImportedWordPressUserMetadata(importedUser),
            cancellationToken);
        if (adminCreateResult.IsSuccess || IndicatesExistingAuthUser(adminCreateResult.ErrorMessage))
        {
            return ImportedPasswordResetMigrationResult.Success(importedUser.WordPressUserId);
        }

        return ImportedPasswordResetMigrationResult.Failure(
            adminCreateResult.ErrorMessage ?? "Kon nie nou die ingevoerde rekening voorberei nie. Probeer asseblief weer.");
    }

    public async Task<SupabaseRecoverySessionResult> ExchangeRecoveryTokenHashAsync(
        string tokenHash,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(tokenHash))
        {
            return SupabaseRecoverySessionResult.Failure("Die herstel-skakel is ongeldig of het verval. Vra asseblief 'n nuwe skakel aan.");
        }

        if (!TryBuildVerifyEndpoint(out var verifyEndpoint))
        {
            return SupabaseRecoverySessionResult.Failure("Supabase is nog nie opgestel nie. Stel asseblief die Supabase URL en publishable key op.");
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, verifyEndpoint)
        {
            Content = JsonContent.Create(new SupabaseTokenHashVerifyRequest("recovery", tokenHash.Trim()))
        };
        request.Headers.TryAddWithoutValidation("apikey", _options.PublishableKey);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _options.PublishableKey);

        HttpResponseMessage response;
        try
        {
            response = await _httpClient.SendAsync(request, cancellationToken);
        }
        catch (HttpRequestException exception)
        {
            _logger.LogWarning(exception, "Supabase recovery token-hash exchange failed.");
            return SupabaseRecoverySessionResult.Failure("Kon nie nou met Supabase koppel nie. Probeer asseblief weer.");
        }

        using (response)
        {
            var responseBody = await response.Content.ReadAsStringAsync(cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                var session = ReadSessionResponse(responseBody);
                if (!string.IsNullOrWhiteSpace(session.AccessToken))
                {
                    return SupabaseRecoverySessionResult.Success(
                        session.AccessToken!,
                        session.RefreshToken,
                        session.UserEmail);
                }
            }

            var errorMessage = ReadErrorMessage(responseBody) ??
                               "Die herstel-skakel is ongeldig of het verval. Vra asseblief 'n nuwe skakel aan.";
            _logger.LogInformation(
                "Supabase recovery token-hash exchange rejected: {StatusCode} {Message}",
                (int)response.StatusCode,
                errorMessage);
            return SupabaseRecoverySessionResult.Failure(errorMessage);
        }
    }

    public async Task<SupabasePasswordResetResult> UpdatePasswordAsync(
        string accessToken,
        string refreshToken,
        string newPassword,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(accessToken) || string.IsNullOrWhiteSpace(refreshToken))
        {
            return SupabasePasswordResetResult.Failure("Die herstel-skakel is ongeldig of het verval. Vra asseblief 'n nuwe skakel aan.");
        }

        if (string.IsNullOrWhiteSpace(newPassword))
        {
            return SupabasePasswordResetResult.Failure("Vul asseblief 'n nuwe wagwoord in.");
        }

        if (!TryBuildUserEndpoint(out var userEndpoint) ||
            !TryBuildRefreshTokenEndpoint(out var refreshTokenEndpoint))
        {
            return SupabasePasswordResetResult.Failure("Supabase is nog nie opgestel nie. Stel asseblief die Supabase URL en publishable key op.");
        }

        var updateResult = await TryUpdatePasswordAsync(
            userEndpoint,
            accessToken.Trim(),
            newPassword,
            cancellationToken);
        if (updateResult.IsSuccess)
        {
            return SupabasePasswordResetResult.Success(updateResult.UserEmail);
        }

        if (updateResult.ShouldRefreshSession)
        {
            var refreshedSession = await TryRefreshAuthenticatedSessionAsync(
                refreshTokenEndpoint,
                refreshToken.Trim(),
                cancellationToken);

            if (!refreshedSession.IsSuccess)
            {
                return SupabasePasswordResetResult.Failure(
                    refreshedSession.ErrorMessage ?? updateResult.ErrorMessage ?? "Kon nie jou wagwoord nou opdateer nie. Probeer asseblief weer.");
            }

            updateResult = await TryUpdatePasswordAsync(
                userEndpoint,
                refreshedSession.AccessToken!,
                newPassword,
                cancellationToken);
            if (updateResult.IsSuccess)
            {
                return SupabasePasswordResetResult.Success(updateResult.UserEmail ?? refreshedSession.UserEmail);
            }
        }

        return SupabasePasswordResetResult.Failure(
            updateResult.ErrorMessage ?? "Kon nie jou wagwoord nou opdateer nie. Probeer asseblief weer.");
    }

    public async Task<SupabasePasswordResetResult> ChangePasswordAsync(
        string currentEmail,
        string currentPassword,
        string newPassword,
        CancellationToken cancellationToken = default)
    {
        var normalizedEmail = currentEmail.Trim();
        if (string.IsNullOrWhiteSpace(normalizedEmail) || !normalizedEmail.Contains('@', StringComparison.Ordinal))
        {
            return SupabasePasswordResetResult.Failure("Jy moet ingeteken wees om jou wagwoord te verander.");
        }

        if (string.IsNullOrWhiteSpace(currentPassword) || currentPassword.Length is < 6 or > 200)
        {
            return SupabasePasswordResetResult.Failure("Vul asseblief jou huidige wagwoord in.");
        }

        if (string.IsNullOrWhiteSpace(newPassword) || newPassword.Length is < 6 or > 200)
        {
            return SupabasePasswordResetResult.Failure("Jou nuwe wagwoord moet tussen 6 en 200 karakters wees.");
        }

        if (string.Equals(currentPassword, newPassword, StringComparison.Ordinal))
        {
            return SupabasePasswordResetResult.Failure("Kies asseblief 'n nuwe wagwoord wat van jou huidige wagwoord verskil.");
        }

        if (!TryBuildTokenEndpoint(out var tokenEndpoint) ||
            !TryBuildUserEndpoint(out var userEndpoint))
        {
            return SupabasePasswordResetResult.Failure("Supabase is nog nie opgestel nie. Stel asseblief die Supabase URL en publishable key op.");
        }

        var authenticatedSession = await TryAuthenticateSessionAsync(
            tokenEndpoint,
            normalizedEmail,
            currentPassword,
            cancellationToken);
        if (!authenticatedSession.IsSuccess)
        {
            return SupabasePasswordResetResult.Failure(
                authenticatedSession.ErrorMessage ?? "Kon nie jou identiteit bevestig nie. Kontroleer jou huidige wagwoord en probeer weer.");
        }

        var updateResult = await TryUpdatePasswordAsync(
            userEndpoint,
            authenticatedSession.AccessToken!,
            newPassword,
            cancellationToken);

        return updateResult.IsSuccess
            ? SupabasePasswordResetResult.Success(updateResult.UserEmail ?? authenticatedSession.UserEmail ?? normalizedEmail)
            : SupabasePasswordResetResult.Failure(
                updateResult.ErrorMessage ?? "Kon nie jou wagwoord nou opdateer nie. Probeer asseblief weer.");
    }

    public async Task<SupabasePasswordResetResult> ForceUpdatePasswordByEmailAsync(
        string email,
        string newPassword,
        CancellationToken cancellationToken = default)
    {
        var normalizedEmail = email.Trim();
        if (string.IsNullOrWhiteSpace(normalizedEmail) || !normalizedEmail.Contains('@', StringComparison.Ordinal))
        {
            return SupabasePasswordResetResult.Failure("Gebruik asseblief 'n geldige e-posadres.");
        }

        if (string.IsNullOrWhiteSpace(newPassword) || newPassword.Length is < 6 or > 200)
        {
            return SupabasePasswordResetResult.Failure("Wagwoord moet tussen 6 en 200 karakters wees.");
        }

        if (!TryBuildAdminUsersEndpoint(out var adminUsersEndpoint))
        {
            _logger.LogWarning(
                "Supabase admin password update skipped because SecretKey or URL is not configured.");
            return SupabasePasswordResetResult.Failure("Supabase SecretKey is nog nie opgestel nie.");
        }

        var userIdResult = await TryFindAdminUserIdByEmailAsync(adminUsersEndpoint, normalizedEmail, cancellationToken);
        if (!userIdResult.IsSuccess)
        {
            return SupabasePasswordResetResult.Failure(
                userIdResult.ErrorMessage ?? "Kon nie Supabase gebruiker nou vind nie.");
        }

        return await TryForceUpdateAdminUserPasswordAsync(
            adminUsersEndpoint,
            userIdResult.UserId!,
            normalizedEmail,
            newPassword,
            cancellationToken);
    }

    public async Task<SupabaseUserDeletionResult> DeleteUserAsync(
        string email,
        CancellationToken cancellationToken = default)
    {
        var normalizedEmail = email.Trim().ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(normalizedEmail) || !normalizedEmail.Contains('@', StringComparison.Ordinal))
        {
            return SupabaseUserDeletionResult.Failure("Gebruik asseblief 'n geldige e-posadres.");
        }

        if (!TryBuildAdminUsersEndpoint(out var adminUsersEndpoint))
        {
            _logger.LogWarning("Supabase auth user deletion skipped because SecretKey or URL is not configured.");
            return SupabaseUserDeletionResult.Failure("Rekeningverwydering is nie tans beskikbaar nie. Probeer asseblief later weer.");
        }

        var userIdResult = await TryFindAdminUserIdByEmailAsync(
            adminUsersEndpoint,
            normalizedEmail,
            cancellationToken);
        if (!userIdResult.IsSuccess)
        {
            return userIdResult.ErrorMessage?.StartsWith("Geen Supabase gebruiker", StringComparison.Ordinal) == true
                ? SupabaseUserDeletionResult.Success()
                : SupabaseUserDeletionResult.Failure(
                    userIdResult.ErrorMessage ?? "Kon nie jou aanmeldrekening nou verwyder nie.");
        }

        var userEndpoint = new Uri(
            $"{adminUsersEndpoint.AbsoluteUri.TrimEnd('/')}/{Uri.EscapeDataString(userIdResult.UserId!)}");
        using var request = new HttpRequestMessage(HttpMethod.Delete, userEndpoint);
        request.Headers.TryAddWithoutValidation("apikey", _options.SecretKey);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _options.SecretKey);

        try
        {
            using var response = await _httpClient.SendAsync(request, cancellationToken);
            if (response.IsSuccessStatusCode || response.StatusCode == HttpStatusCode.NotFound)
            {
                return SupabaseUserDeletionResult.Success();
            }

            var responseBody = await response.Content.ReadAsStringAsync(cancellationToken);
            var errorMessage = ReadErrorMessage(responseBody) ?? "Kon nie jou aanmeldrekening nou verwyder nie.";
            _logger.LogWarning(
                "Supabase auth user deletion rejected: Status={StatusCode} Message={Message}",
                (int)response.StatusCode,
                errorMessage);
            return SupabaseUserDeletionResult.Failure(errorMessage);
        }
        catch (HttpRequestException exception)
        {
            _logger.LogWarning(exception, "Supabase auth user deletion request failed.");
            return SupabaseUserDeletionResult.Failure("Kon nie nou met die rekeningdiens koppel nie. Probeer asseblief weer.");
        }
    }

    public async Task<SupabaseEmailChangeResult> RequestEmailChangeAsync(
        string currentEmail,
        string currentPassword,
        string newEmail,
        string redirectTo,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(currentEmail) ||
            string.IsNullOrWhiteSpace(currentPassword) ||
            string.IsNullOrWhiteSpace(newEmail))
        {
            return SupabaseEmailChangeResult.Failure("Vul asseblief jou huidige wagwoord en nuwe e-posadres in.");
        }

        if (string.IsNullOrWhiteSpace(redirectTo))
        {
            return SupabaseEmailChangeResult.Failure("Kon nie die e-pos bevestiging-skakel voorberei nie. Probeer asseblief weer.");
        }

        if (!TryBuildTokenEndpoint(out var tokenEndpoint) ||
            !TryBuildUserEndpoint(out var userEndpoint))
        {
            return SupabaseEmailChangeResult.Failure("Supabase is nog nie opgestel nie. Stel asseblief die Supabase URL en publishable key op.");
        }

        var authenticatedSession = await TryAuthenticateSessionAsync(
            tokenEndpoint,
            currentEmail.Trim(),
            currentPassword,
            cancellationToken);
        if (!authenticatedSession.IsSuccess)
        {
            return SupabaseEmailChangeResult.Failure(
                authenticatedSession.ErrorMessage ?? "Kon nie jou identiteit bevestig nie. Kontroleer jou wagwoord en probeer weer.");
        }

        var requestResult = await TryRequestEmailChangeAsync(
            userEndpoint,
            authenticatedSession.AccessToken!,
            newEmail.Trim(),
            redirectTo.Trim(),
            cancellationToken);

        return requestResult.IsSuccess
            ? SupabaseEmailChangeResult.Success(authenticatedSession.UserEmail ?? currentEmail)
            : SupabaseEmailChangeResult.Failure(
                requestResult.ErrorMessage ?? "Kon nie nou jou e-posadres verander nie. Probeer asseblief weer.");
    }

    public async Task<SupabaseSessionUserResult> ResolveUserSessionAsync(
        string accessToken,
        string refreshToken,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(accessToken) || string.IsNullOrWhiteSpace(refreshToken))
        {
            return SupabaseSessionUserResult.Failure("Die bevestiging-skakel is ongeldig of het verval. Probeer asseblief weer.");
        }

        if (!TryBuildUserEndpoint(out var userEndpoint) ||
            !TryBuildRefreshTokenEndpoint(out var refreshTokenEndpoint))
        {
            return SupabaseSessionUserResult.Failure("Supabase is nog nie opgestel nie. Stel asseblief die Supabase URL en publishable key op.");
        }

        var resolveResult = await TryGetAuthenticatedUserAsync(
            userEndpoint,
            accessToken.Trim(),
            cancellationToken);
        if (resolveResult.IsSuccess)
        {
            return SupabaseSessionUserResult.Success(resolveResult.UserEmail);
        }

        if (!resolveResult.ShouldRefreshSession)
        {
            return SupabaseSessionUserResult.Failure(
                resolveResult.ErrorMessage ?? "Kon nie jou bevestiging-skakel bevestig nie. Probeer asseblief weer.");
        }

        var refreshedSession = await TryRefreshAuthenticatedSessionAsync(
            refreshTokenEndpoint,
            refreshToken.Trim(),
            cancellationToken);
        if (!refreshedSession.IsSuccess || string.IsNullOrWhiteSpace(refreshedSession.AccessToken))
        {
            return SupabaseSessionUserResult.Failure(
                refreshedSession.ErrorMessage ?? resolveResult.ErrorMessage ?? "Kon nie jou bevestiging-skakel bevestig nie. Probeer asseblief weer.");
        }

        resolveResult = await TryGetAuthenticatedUserAsync(
            userEndpoint,
            refreshedSession.AccessToken,
            cancellationToken);

        return resolveResult.IsSuccess
            ? SupabaseSessionUserResult.Success(resolveResult.UserEmail ?? refreshedSession.UserEmail)
            : SupabaseSessionUserResult.Failure(
                resolveResult.ErrorMessage ?? "Kon nie jou bevestiging-skakel bevestig nie. Probeer asseblief weer.");
    }

    public Task<SupabaseOAuthStartResult> StartGoogleSignInAsync(
        string redirectTo,
        bool useImplicitFlow,
        CancellationToken cancellationToken = default) =>
        StartOAuthSignInAsync(Constants.Provider.Google, "Google", redirectTo, useImplicitFlow, cancellationToken);

    public Task<SupabaseOAuthStartResult> StartAppleSignInAsync(
        string redirectTo,
        CancellationToken cancellationToken = default) =>
        StartOAuthSignInAsync(Constants.Provider.Apple, "Apple", redirectTo, false, cancellationToken);

    private async Task<SupabaseOAuthStartResult> StartOAuthSignInAsync(
        Constants.Provider provider,
        string providerName,
        string redirectTo,
        bool useImplicitFlow,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(redirectTo))
        {
            return SupabaseOAuthStartResult.Failure($"Kon nie {providerName}-aanmelding begin nie. Probeer asseblief weer.");
        }

        var supabaseClient = await CreateSupabaseClientAsync(cancellationToken);
        if (supabaseClient is null)
        {
            return SupabaseOAuthStartResult.Failure("Supabase is nog nie opgestel nie. Stel asseblief die Supabase URL en publishable key op.");
        }

        try
        {
            var providerState = await supabaseClient.Auth.SignIn(
                provider,
                new SignInOptions
                {
                    RedirectTo = redirectTo,
                    FlowType = useImplicitFlow
                        ? Constants.OAuthFlowType.Implicit
                        : Constants.OAuthFlowType.PKCE
                });

            if (providerState?.Uri is null)
            {
                return SupabaseOAuthStartResult.Failure($"Kon nie {providerName}-aanmelding begin nie. Probeer asseblief weer.");
            }

            return SupabaseOAuthStartResult.Success(providerState.Uri, providerState.PKCEVerifier);
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "Supabase {Provider} OAuth start failed.", providerName);
            return SupabaseOAuthStartResult.Failure($"Kon nie nou met {providerName} koppel nie. Probeer asseblief weer.");
        }
    }

    public Task<SupabaseOAuthExchangeResult> ExchangeGoogleAuthCodeAsync(
        string authCode,
        string codeVerifier,
        CancellationToken cancellationToken = default) =>
        ExchangeOAuthAuthCodeAsync("Google", authCode, codeVerifier, cancellationToken);

    public Task<SupabaseOAuthExchangeResult> ExchangeAppleAuthCodeAsync(
        string authCode,
        string codeVerifier,
        CancellationToken cancellationToken = default) =>
        ExchangeOAuthAuthCodeAsync("Apple", authCode, codeVerifier, cancellationToken);

    private async Task<SupabaseOAuthExchangeResult> ExchangeOAuthAuthCodeAsync(
        string providerName,
        string authCode,
        string codeVerifier,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(authCode) || string.IsNullOrWhiteSpace(codeVerifier))
        {
            return SupabaseOAuthExchangeResult.Failure($"{providerName}-aanmelding kon nie bevestig word nie. Probeer asseblief weer.");
        }

        var supabaseClient = await CreateSupabaseClientAsync(cancellationToken);
        if (supabaseClient is null)
        {
            return SupabaseOAuthExchangeResult.Failure("Supabase is nog nie opgestel nie. Stel asseblief die Supabase URL en publishable key op.");
        }

        try
        {
            var session = await supabaseClient.Auth.ExchangeCodeForSession(codeVerifier, authCode);
            return CreateGoogleOAuthExchangeResult(session, providerName);
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "Supabase {Provider} OAuth code exchange failed.", providerName);
            return SupabaseOAuthExchangeResult.Failure($"{providerName}-aanmelding het misluk. Probeer asseblief weer.");
        }
    }

    public async Task<SupabaseOAuthExchangeResult> ExchangeGoogleImplicitSessionAsync(
        Uri callbackUri,
        CancellationToken cancellationToken = default)
    {
        if (callbackUri is null)
        {
            return SupabaseOAuthExchangeResult.Failure("Google-aanmelding kon nie bevestig word nie. Probeer asseblief weer.");
        }

        var supabaseClient = await CreateSupabaseClientAsync(cancellationToken);
        if (supabaseClient is null)
        {
            return SupabaseOAuthExchangeResult.Failure("Supabase is nog nie opgestel nie. Stel asseblief die Supabase URL en publishable key op.");
        }

        try
        {
            var session = await supabaseClient.Auth.GetSessionFromUrl(callbackUri, false);
            return CreateGoogleOAuthExchangeResult(session);
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "Supabase Google implicit OAuth session parse failed.");
            return SupabaseOAuthExchangeResult.Failure("Google-aanmelding het misluk. Probeer asseblief weer.");
        }
    }

    public async Task<SupabaseOAuthExchangeResult> ExchangeAppleIdentityTokenAsync(
        string identityToken,
        string nonce,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(identityToken) || string.IsNullOrWhiteSpace(nonce))
        {
            return SupabaseOAuthExchangeResult.Failure("Apple aanmelding kon nie bevestig word nie. Probeer asseblief weer.");
        }

        if (!TryBuildIdTokenEndpoint(out var tokenEndpoint))
        {
            return SupabaseOAuthExchangeResult.Failure("Supabase is nog nie opgestel nie. Stel asseblief die Supabase URL en publishable key op.");
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, tokenEndpoint)
        {
            Content = JsonContent.Create(new SupabaseAppleIdTokenRequest(
                Provider: "apple",
                IdentityToken: identityToken.Trim(),
                Nonce: nonce.Trim()))
        };
        request.Headers.TryAddWithoutValidation("apikey", _options.PublishableKey);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _options.PublishableKey);

        HttpResponseMessage response;
        try
        {
            response = await _httpClient.SendAsync(request, cancellationToken);
        }
        catch (HttpRequestException exception)
        {
            _logger.LogWarning(exception, "Supabase Apple identity-token exchange failed.");
            return SupabaseOAuthExchangeResult.Failure("Kon nie nou met Apple koppel nie. Probeer asseblief weer.");
        }

        using (response)
        {
            var responseBody = await response.Content.ReadAsStringAsync(cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                var email = ReadUserEmail(responseBody);
                return string.IsNullOrWhiteSpace(email)
                    ? SupabaseOAuthExchangeResult.Failure("Kon nie jou Apple-profiel lees nie. Probeer asseblief weer.")
                    : SupabaseOAuthExchangeResult.Success(email, null, null, null);
            }

            var errorMessage = ReadErrorMessage(responseBody) ?? "Apple aanmelding het misluk. Probeer asseblief weer.";
            _logger.LogInformation(
                "Supabase Apple identity-token exchange rejected: {StatusCode} {Message}",
                (int)response.StatusCode,
                errorMessage);
            return SupabaseOAuthExchangeResult.Failure(errorMessage);
        }
    }

    private async Task<SupabaseSignInResult> ExecuteAuthRequestAsync(
        Uri endpoint,
        object requestPayload,
        string failureFallbackMessage,
        string requestActionName,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = JsonContent.Create(requestPayload)
        };
        request.Headers.TryAddWithoutValidation("apikey", _options.PublishableKey);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _options.PublishableKey);

        HttpResponseMessage response;
        try
        {
            response = await _httpClient.SendAsync(request, cancellationToken);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return SupabaseSignInResult.Failure("Die aanmelddiens het te lank geneem om te antwoord. Probeer asseblief weer.", "auth_unavailable");
        }
        catch (HttpRequestException exception)
        {
            _logger.LogWarning(exception, "Supabase {RequestActionName} request failed.", requestActionName);
            return SupabaseSignInResult.Failure("Kon nie nou met Supabase koppel nie. Probeer asseblief weer.", "auth_unavailable");
        }

        using (response)
        {
            var responseBody = await response.Content.ReadAsStringAsync(cancellationToken);

            if (response.IsSuccessStatusCode)
            {
                var responseEmail = ReadUserEmail(responseBody);
                return SupabaseSignInResult.Success(responseEmail);
            }

            var errorMessage = ReadErrorMessage(responseBody) ?? failureFallbackMessage;
            var reason = AuthRequestDiagnosticsMiddleware.ProviderFailureReason(response.StatusCode, responseBody);
            _logger.LogInformation("Supabase {RequestActionName} rejected: StatusCode={StatusCode} Reason={Reason}", requestActionName, (int)response.StatusCode, reason);
            return SupabaseSignInResult.Failure(errorMessage, reason);
        }
    }

    private bool TryBuildTokenEndpoint(out Uri tokenEndpoint)
    {
        tokenEndpoint = default!;
        if (string.IsNullOrWhiteSpace(_options.Url) || string.IsNullOrWhiteSpace(_options.PublishableKey))
        {
            return false;
        }

        if (!Uri.TryCreate(_options.Url, UriKind.Absolute, out var supabaseUri))
        {
            _logger.LogWarning("Supabase URL is invalid: {SupabaseUrl}", _options.Url);
            return false;
        }

        tokenEndpoint = new Uri(supabaseUri, "auth/v1/token?grant_type=password");
        return true;
    }

    private bool TryBuildIdTokenEndpoint(out Uri tokenEndpoint)
    {
        tokenEndpoint = default!;
        if (string.IsNullOrWhiteSpace(_options.Url) || string.IsNullOrWhiteSpace(_options.PublishableKey))
        {
            return false;
        }

        if (!Uri.TryCreate(_options.Url, UriKind.Absolute, out var supabaseUri))
        {
            _logger.LogWarning("Supabase URL is invalid: {SupabaseUrl}", _options.Url);
            return false;
        }

        tokenEndpoint = new Uri(supabaseUri, "auth/v1/token?grant_type=id_token");
        return true;
    }

    private bool TryBuildSignupEndpoint(out Uri signupEndpoint)
    {
        signupEndpoint = default!;
        if (string.IsNullOrWhiteSpace(_options.Url) || string.IsNullOrWhiteSpace(_options.PublishableKey))
        {
            return false;
        }

        if (!Uri.TryCreate(_options.Url, UriKind.Absolute, out var supabaseUri))
        {
            _logger.LogWarning("Supabase URL is invalid: {SupabaseUrl}", _options.Url);
            return false;
        }

        signupEndpoint = new Uri(supabaseUri, "auth/v1/signup");
        return true;
    }

    private bool TryBuildRecoverEndpoint(out Uri recoverEndpoint)
    {
        recoverEndpoint = default!;
        if (string.IsNullOrWhiteSpace(_options.Url) || string.IsNullOrWhiteSpace(_options.PublishableKey))
        {
            return false;
        }

        if (!Uri.TryCreate(_options.Url, UriKind.Absolute, out var supabaseUri))
        {
            _logger.LogWarning("Supabase URL is invalid: {SupabaseUrl}", _options.Url);
            return false;
        }

        recoverEndpoint = new Uri(supabaseUri, "auth/v1/recover");
        return true;
    }

    private bool TryBuildVerifyEndpoint(out Uri verifyEndpoint)
    {
        verifyEndpoint = default!;
        if (string.IsNullOrWhiteSpace(_options.Url) || string.IsNullOrWhiteSpace(_options.PublishableKey))
        {
            return false;
        }

        if (!Uri.TryCreate(_options.Url, UriKind.Absolute, out var supabaseUri))
        {
            _logger.LogWarning("Supabase URL is invalid: {SupabaseUrl}", _options.Url);
            return false;
        }

        verifyEndpoint = new Uri(supabaseUri, "auth/v1/verify");
        return true;
    }

    private bool TryBuildUserEndpoint(out Uri userEndpoint)
    {
        userEndpoint = default!;
        if (string.IsNullOrWhiteSpace(_options.Url) || string.IsNullOrWhiteSpace(_options.PublishableKey))
        {
            return false;
        }

        if (!Uri.TryCreate(_options.Url, UriKind.Absolute, out var supabaseUri))
        {
            _logger.LogWarning("Supabase URL is invalid: {SupabaseUrl}", _options.Url);
            return false;
        }

        userEndpoint = new Uri(supabaseUri, "auth/v1/user");
        return true;
    }

    private bool TryBuildRefreshTokenEndpoint(out Uri refreshTokenEndpoint)
    {
        refreshTokenEndpoint = default!;
        if (string.IsNullOrWhiteSpace(_options.Url) || string.IsNullOrWhiteSpace(_options.PublishableKey))
        {
            return false;
        }

        if (!Uri.TryCreate(_options.Url, UriKind.Absolute, out var supabaseUri))
        {
            _logger.LogWarning("Supabase URL is invalid: {SupabaseUrl}", _options.Url);
            return false;
        }

        refreshTokenEndpoint = new Uri(supabaseUri, "auth/v1/token?grant_type=refresh_token");
        return true;
    }

    private bool TryBuildAdminUsersEndpoint(out Uri adminUsersEndpoint)
    {
        adminUsersEndpoint = default!;
        if (string.IsNullOrWhiteSpace(_options.Url) || string.IsNullOrWhiteSpace(_options.SecretKey))
        {
            return false;
        }

        if (!Uri.TryCreate(_options.Url, UriKind.Absolute, out var supabaseUri))
        {
            _logger.LogWarning("Supabase URL is invalid: {SupabaseUrl}", _options.Url);
            return false;
        }

        adminUsersEndpoint = new Uri(supabaseUri, "auth/v1/admin/users");
        return true;
    }

    private bool TryBuildAdminGenerateLinkEndpoint(out Uri generateLinkEndpoint)
    {
        generateLinkEndpoint = default!;
        if (string.IsNullOrWhiteSpace(_options.Url) || string.IsNullOrWhiteSpace(_options.SecretKey))
        {
            return false;
        }

        if (!Uri.TryCreate(_options.Url, UriKind.Absolute, out var supabaseUri))
        {
            _logger.LogWarning("Supabase URL is invalid: {SupabaseUrl}", _options.Url);
            return false;
        }

        generateLinkEndpoint = new Uri(supabaseUri, "auth/v1/admin/generate_link");
        return true;
    }

    private async Task<SupabaseSignInResult> TryCreateConfirmedUserWithAdminApiAsync(
        string email,
        string password,
        SupabasePasswordSignUpMetadata? metadata,
        CancellationToken cancellationToken)
    {
        if (!TryBuildAdminUsersEndpoint(out var adminUsersEndpoint))
        {
            _logger.LogWarning(
                "Supabase admin signup fallback skipped because SecretKey or URL is not configured.");
            return SupabaseSignInResult.Failure(
                "Registrasie kon nie voltooi nie omdat bevestigings-e-pos tans nie beskikbaar is nie.");
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, adminUsersEndpoint)
        {
            Content = JsonContent.Create(new SupabaseAdminCreateUserRequest(
                Email: email,
                Password: password,
                EmailConfirm: true,
                UserMetadata: metadata))
        };
        request.Headers.TryAddWithoutValidation("apikey", _options.SecretKey);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _options.SecretKey);

        HttpResponseMessage response;
        try
        {
            response = await _httpClient.SendAsync(request, cancellationToken);
        }
        catch (HttpRequestException exception)
        {
            _logger.LogWarning(exception, "Supabase admin create user fallback failed.");
            return SupabaseSignInResult.Failure(
                "Registrasie kon nie voltooi nie omdat bevestigings-e-pos tans nie beskikbaar is nie.");
        }

        using (response)
        {
            var responseBody = await response.Content.ReadAsStringAsync(cancellationToken);

            if (response.IsSuccessStatusCode)
            {
                var responseEmail = ReadUserEmail(responseBody);
                _logger.LogInformation(
                    "Supabase admin create confirmed user succeeded for {Email}.",
                    email);
                return SupabaseSignInResult.Success(responseEmail ?? email);
            }

            var errorMessage = NormalizeSupabaseMessage(ReadErrorMessage(responseBody)
                ?? "Registrasie kon nie voltooi word nie. Probeer asseblief weer.");
            _logger.LogWarning(
                "Supabase admin create user fallback rejected: {StatusCode} {Message}",
                (int)response.StatusCode,
                errorMessage);
            return SupabaseSignInResult.Failure(errorMessage);
        }
    }

    private async Task<AdminUserIdLookupResult> TryFindAdminUserIdByEmailAsync(
        Uri adminUsersEndpoint,
        string email,
        CancellationToken cancellationToken)
    {
        const int perPage = 1000;
        const int maxPages = 100;
        // Avoid reading unrelated auth records; the API filter is a partial match,
        // so still require an exact email match below before using a user ID.
        var emailFilter = Uri.EscapeDataString(email);

        for (var page = 1; page <= maxPages; page++)
        {
            var pageUri = new Uri(adminUsersEndpoint, $"?page={page.ToString(CultureInfo.InvariantCulture)}&per_page={perPage.ToString(CultureInfo.InvariantCulture)}&filter={emailFilter}");
            using var request = new HttpRequestMessage(HttpMethod.Get, pageUri);
            request.Headers.TryAddWithoutValidation("apikey", _options.SecretKey);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _options.SecretKey);

            HttpResponseMessage response;
            try
            {
                response = await _httpClient.SendAsync(request, cancellationToken);
            }
            catch (HttpRequestException exception)
            {
                _logger.LogWarning(exception, "Supabase admin user lookup failed.");
                return AdminUserIdLookupResult.Failure("Kon nie nou met Supabase koppel nie. Probeer asseblief weer.");
            }

            using (response)
            {
                var responseBody = await response.Content.ReadAsStringAsync(cancellationToken);
                if (!response.IsSuccessStatusCode)
                {
                    var errorMessage = ReadErrorMessage(responseBody) ?? "Kon nie Supabase gebruiker nou vind nie.";
                    _logger.LogWarning(
                        "Supabase admin user lookup rejected: {StatusCode} {Message}",
                        (int)response.StatusCode,
                        errorMessage);
                    return AdminUserIdLookupResult.Failure(errorMessage);
                }

                var users = ReadAdminUsers(responseBody);
                var matchedUser = users.FirstOrDefault(user =>
                    string.Equals(user.Email, email, StringComparison.OrdinalIgnoreCase));
                if (matchedUser is not null)
                {
                    return AdminUserIdLookupResult.Success(matchedUser.Id);
                }

                if (users.Count < perPage)
                {
                    return AdminUserIdLookupResult.Failure("Geen Supabase gebruiker is vir hierdie e-posadres gevind nie.");
                }
            }
        }

        return AdminUserIdLookupResult.Failure("Kon nie Supabase gebruiker nou vind nie.");
    }

    private async Task<SupabasePasswordResetResult> TryForceUpdateAdminUserPasswordAsync(
        Uri adminUsersEndpoint,
        string userId,
        string email,
        string newPassword,
        CancellationToken cancellationToken)
    {
        var userEndpoint = new Uri($"{adminUsersEndpoint.AbsoluteUri.TrimEnd('/')}/{Uri.EscapeDataString(userId)}");
        using var request = new HttpRequestMessage(HttpMethod.Put, userEndpoint)
        {
            Content = JsonContent.Create(new SupabaseAdminPasswordUpdateRequest(newPassword))
        };
        request.Headers.TryAddWithoutValidation("apikey", _options.SecretKey);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _options.SecretKey);

        HttpResponseMessage response;
        try
        {
            response = await _httpClient.SendAsync(request, cancellationToken);
        }
        catch (HttpRequestException exception)
        {
            _logger.LogWarning(exception, "Supabase admin password update request failed.");
            return SupabasePasswordResetResult.Failure("Kon nie nou met Supabase koppel nie. Probeer asseblief weer.");
        }

        using (response)
        {
            var responseBody = await response.Content.ReadAsStringAsync(cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                return SupabasePasswordResetResult.Success(ReadUserEmail(responseBody) ?? email);
            }

            var errorMessage = ReadErrorMessage(responseBody) ?? "Kon nie wagwoord nou verander nie.";
            _logger.LogWarning(
                "Supabase admin password update rejected: {StatusCode} {Message}",
                (int)response.StatusCode,
                errorMessage);
            return SupabasePasswordResetResult.Failure(errorMessage);
        }
    }

    private async Task<PasswordUpdateAttemptResult> TryUpdatePasswordAsync(
        Uri userEndpoint,
        string accessToken,
        string newPassword,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, userEndpoint)
        {
            Content = JsonContent.Create(new SupabasePasswordUpdateRequest(newPassword))
        };
        request.Headers.TryAddWithoutValidation("apikey", _options.PublishableKey);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);

        HttpResponseMessage response;
        try
        {
            response = await _httpClient.SendAsync(request, cancellationToken);
        }
        catch (HttpRequestException exception)
        {
            _logger.LogWarning(exception, "Supabase password update request failed.");
            return PasswordUpdateAttemptResult.Failure(
                "Kon nie nou met Supabase koppel nie. Probeer asseblief weer.",
                shouldRefreshSession: false);
        }

        using (response)
        {
            var responseBody = await response.Content.ReadAsStringAsync(cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                return PasswordUpdateAttemptResult.Success(ReadUserEmail(responseBody));
            }

            var errorMessage = ReadErrorMessage(responseBody) ?? "Kon nie jou wagwoord nou opdateer nie. Probeer asseblief weer.";
            _logger.LogInformation(
                "Supabase password update rejected: {StatusCode} {Message}",
                (int)response.StatusCode,
                errorMessage);
            return PasswordUpdateAttemptResult.Failure(
                errorMessage,
                ShouldRefreshAuthenticatedSession(response.StatusCode, errorMessage));
        }
    }

    private async Task<AuthenticatedSessionResult> TryAuthenticateSessionAsync(
        Uri tokenEndpoint,
        string email,
        string password,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, tokenEndpoint)
        {
            Content = JsonContent.Create(new SupabasePasswordSignInRequest(email, password))
        };
        request.Headers.TryAddWithoutValidation("apikey", _options.PublishableKey);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _options.PublishableKey);

        HttpResponseMessage response;
        try
        {
            response = await _httpClient.SendAsync(request, cancellationToken);
        }
        catch (HttpRequestException exception)
        {
            _logger.LogWarning(exception, "Supabase session authentication request failed.");
            return AuthenticatedSessionResult.Failure("Kon nie nou met Supabase koppel nie. Probeer asseblief weer.");
        }

        using (response)
        {
            var responseBody = await response.Content.ReadAsStringAsync(cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                var session = ReadSessionResponse(responseBody);
                if (!string.IsNullOrWhiteSpace(session.AccessToken))
                {
                    return AuthenticatedSessionResult.Success(
                        session.AccessToken!,
                        session.RefreshToken,
                        session.UserEmail ?? email);
                }
            }

            var errorMessage = ReadErrorMessage(responseBody) ?? "Kon nie jou identiteit bevestig nie. Kontroleer jou wagwoord en probeer weer.";
            _logger.LogInformation(
                "Supabase session authentication rejected: {StatusCode} {Message}",
                (int)response.StatusCode,
                errorMessage);
            return AuthenticatedSessionResult.Failure(errorMessage);
        }
    }

    private async Task<EmailChangeAttemptResult> TryRequestEmailChangeAsync(
        Uri userEndpoint,
        string accessToken,
        string newEmail,
        string redirectTo,
        CancellationToken cancellationToken)
    {
        var requestUri = new Uri(QueryHelpers.AddQueryString(userEndpoint.ToString(), "redirect_to", redirectTo));

        using var request = new HttpRequestMessage(HttpMethod.Put, requestUri)
        {
            Content = JsonContent.Create(new SupabaseEmailUpdateRequest(newEmail))
        };
        request.Headers.TryAddWithoutValidation("apikey", _options.PublishableKey);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);

        HttpResponseMessage response;
        try
        {
            response = await _httpClient.SendAsync(request, cancellationToken);
        }
        catch (HttpRequestException exception)
        {
            _logger.LogWarning(exception, "Supabase email change request failed.");
            return EmailChangeAttemptResult.Failure("Kon nie nou met Supabase koppel nie. Probeer asseblief weer.");
        }

        using (response)
        {
            var responseBody = await response.Content.ReadAsStringAsync(cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                return EmailChangeAttemptResult.Success();
            }

            var errorMessage = ReadErrorMessage(responseBody) ?? "Kon nie nou jou e-posadres verander nie. Probeer asseblief weer.";
            _logger.LogInformation(
                "Supabase email change rejected: {StatusCode} {Message}",
                (int)response.StatusCode,
                errorMessage);
            return EmailChangeAttemptResult.Failure(errorMessage);
        }
    }

    private async Task<AuthenticatedUserLookupResult> TryGetAuthenticatedUserAsync(
        Uri userEndpoint,
        string accessToken,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, userEndpoint);
        request.Headers.TryAddWithoutValidation("apikey", _options.PublishableKey);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);

        HttpResponseMessage response;
        try
        {
            response = await _httpClient.SendAsync(request, cancellationToken);
        }
        catch (HttpRequestException exception)
        {
            _logger.LogWarning(exception, "Supabase authenticated user lookup failed.");
            return AuthenticatedUserLookupResult.Failure(
                "Kon nie nou met Supabase koppel nie. Probeer asseblief weer.",
                shouldRefreshSession: false);
        }

        using (response)
        {
            var responseBody = await response.Content.ReadAsStringAsync(cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                return AuthenticatedUserLookupResult.Success(ReadUserEmail(responseBody));
            }

            var errorMessage = ReadErrorMessage(responseBody) ?? "Die bevestiging-skakel is ongeldig of het verval. Probeer asseblief weer.";
            _logger.LogInformation(
                "Supabase authenticated user lookup rejected: {StatusCode} {Message}",
                (int)response.StatusCode,
                errorMessage);
            return AuthenticatedUserLookupResult.Failure(
                errorMessage,
                ShouldRefreshAuthenticatedSession(response.StatusCode, errorMessage));
        }
    }

    private async Task<RefreshedSessionResult> TryRefreshAuthenticatedSessionAsync(
        Uri refreshTokenEndpoint,
        string refreshToken,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, refreshTokenEndpoint)
        {
            Content = JsonContent.Create(new SupabaseRefreshTokenRequest(refreshToken))
        };
        request.Headers.TryAddWithoutValidation("apikey", _options.PublishableKey);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _options.PublishableKey);

        HttpResponseMessage response;
        try
        {
            response = await _httpClient.SendAsync(request, cancellationToken);
        }
        catch (HttpRequestException exception)
        {
            _logger.LogWarning(exception, "Supabase password recovery session refresh failed.");
            return RefreshedSessionResult.Failure("Kon nie nou met Supabase koppel nie. Probeer asseblief weer.");
        }

        using (response)
        {
            var responseBody = await response.Content.ReadAsStringAsync(cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                var tokenResponse = ReadSessionResponse(responseBody);
                if (!string.IsNullOrWhiteSpace(tokenResponse.AccessToken))
                {
                    return RefreshedSessionResult.Success(
                        tokenResponse.AccessToken!,
                        tokenResponse.RefreshToken ?? refreshToken,
                        tokenResponse.UserEmail);
                }
            }

            var errorMessage = ReadErrorMessage(responseBody) ?? "Die herstel-skakel is ongeldig of het verval. Vra asseblief 'n nuwe skakel aan.";
            _logger.LogInformation(
                "Supabase password recovery session refresh rejected: {StatusCode} {Message}",
                (int)response.StatusCode,
                errorMessage);
            return RefreshedSessionResult.Failure(errorMessage);
        }
    }

    private static string? ReadUserEmail(string responseBody)
    {
        if (string.IsNullOrWhiteSpace(responseBody))
        {
            return null;
        }

        try
        {
            using var doc = JsonDocument.Parse(responseBody);
            if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                doc.RootElement.TryGetProperty("email", out var rootEmailNode) &&
                rootEmailNode.ValueKind == JsonValueKind.String)
            {
                return rootEmailNode.GetString();
            }

            if (doc.RootElement.TryGetProperty("user", out var userNode) &&
                userNode.ValueKind == JsonValueKind.Object &&
                userNode.TryGetProperty("email", out var emailNode) &&
                emailNode.ValueKind == JsonValueKind.String)
            {
                return emailNode.GetString();
            }
        }
        catch (JsonException)
        {
            return null;
        }

        return null;
    }

    private static SessionResponse ReadSessionResponse(string responseBody)
    {
        if (string.IsNullOrWhiteSpace(responseBody))
        {
            return new SessionResponse(null, null, null);
        }

        try
        {
            using var doc = JsonDocument.Parse(responseBody);
            var root = doc.RootElement;

            var accessToken = root.TryGetProperty("access_token", out var accessTokenNode) &&
                              accessTokenNode.ValueKind == JsonValueKind.String
                ? accessTokenNode.GetString()
                : null;
            var refreshToken = root.TryGetProperty("refresh_token", out var refreshTokenNode) &&
                               refreshTokenNode.ValueKind == JsonValueKind.String
                ? refreshTokenNode.GetString()
                : null;

            return new SessionResponse(accessToken, refreshToken, ReadUserEmail(responseBody));
        }
        catch (JsonException)
        {
            return new SessionResponse(null, null, null);
        }
    }

    private static string? ReadErrorMessage(string responseBody)
    {
        if (string.IsNullOrWhiteSpace(responseBody))
        {
            return null;
        }

        try
        {
            using var doc = JsonDocument.Parse(responseBody);
            var root = doc.RootElement;

            foreach (var key in new[] { "msg", "error_description", "message", "error" })
            {
                if (root.TryGetProperty(key, out var node) && node.ValueKind == JsonValueKind.String)
                {
                    var message = node.GetString();
                    if (!string.IsNullOrWhiteSpace(message))
                    {
                        return NormalizeSupabaseMessage(message);
                    }
                }
            }
        }
        catch (JsonException)
        {
            return null;
        }

        return null;
    }

    private static string NormalizeSupabaseMessage(string message)
    {
        if (message.Contains("Invalid login credentials", StringComparison.OrdinalIgnoreCase))
        {
            return "Ongeldige e-pos of wagwoord. Probeer asseblief weer.";
        }

        if (message.Contains("Email not confirmed", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("email_not_confirmed", StringComparison.OrdinalIgnoreCase))
        {
            return "Jou e-posadres is nog nie bevestig nie. Bevestig asseblief jou e-posadres en probeer weer.";
        }

        if (message.Contains("User already registered", StringComparison.OrdinalIgnoreCase))
        {
            return "Hierdie e-posadres is reeds geregistreer. Teken asseblief in.";
        }

        if (message.Contains("email address is already in use", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("email address has already been registered", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("email address is already registered", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("already been registered", StringComparison.OrdinalIgnoreCase))
        {
            return "Daardie e-posadres word reeds deur 'n ander rekening gebruik.";
        }

        if (message.Contains("new email address should be different", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("same as your current email", StringComparison.OrdinalIgnoreCase))
        {
            return "Gebruik asseblief 'n nuwe e-posadres wat verskil van jou huidige een.";
        }

        if (message.Contains("For security purposes", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("rate limit", StringComparison.OrdinalIgnoreCase))
        {
            return "Wag asseblief 'n oomblik voor jy weer probeer.";
        }

        if (message.Contains("Error sending confirmation email", StringComparison.OrdinalIgnoreCase))
        {
            return "Kon nie bevestigings-e-pos stuur nie. Probeer asseblief weer.";
        }

        if (message.Contains("invalid or has expired", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("expired", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("invalid token", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("jwt", StringComparison.OrdinalIgnoreCase))
        {
            return "Die herstel-skakel is ongeldig of het verval. Vra asseblief 'n nuwe skakel aan.";
        }

        if (message.Contains("same password", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("different from the old password", StringComparison.OrdinalIgnoreCase))
        {
            return "Gebruik asseblief 'n nuwe wagwoord wat verskil van jou vorige een.";
        }

        return message;
    }

    private static bool ShouldFallbackToAdminCreateUser(string? message) =>
        !string.IsNullOrWhiteSpace(message) &&
        message.Contains("bevestigings-e-pos", StringComparison.OrdinalIgnoreCase);

    private static bool IndicatesExistingAuthUser(string? message) =>
        !string.IsNullOrWhiteSpace(message) &&
        (message.Contains("reeds deur 'n ander rekening gebruik", StringComparison.OrdinalIgnoreCase) ||
         message.Contains("already", StringComparison.OrdinalIgnoreCase));

    private static bool ShouldRefreshAuthenticatedSession(HttpStatusCode statusCode, string? errorMessage) =>
        statusCode == HttpStatusCode.Unauthorized ||
        (!string.IsNullOrWhiteSpace(errorMessage) &&
         (errorMessage.Contains("verval", StringComparison.OrdinalIgnoreCase) ||
          errorMessage.Contains("jwt", StringComparison.OrdinalIgnoreCase)));

    private static SupabaseOAuthExchangeResult CreateGoogleOAuthExchangeResult(Session? session, string providerName = "Google")
    {
        var email = session?.User?.Email;
        if (string.IsNullOrWhiteSpace(email))
        {
            return SupabaseOAuthExchangeResult.Failure($"Kon nie jou {providerName}-profiel lees nie. Probeer asseblief weer.");
        }

        var userMetadata = session?.User?.UserMetadata;
        var firstName = ReadMetadataString(userMetadata, "first_name", "given_name");
        var lastName = ReadMetadataString(userMetadata, "last_name", "family_name");
        var displayName = ReadMetadataString(userMetadata, "display_name", "name", "full_name");

        return SupabaseOAuthExchangeResult.Success(email, firstName, lastName, displayName);
    }

    private async Task<global::Supabase.Client?> CreateSupabaseClientAsync(CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(_options.Url) || string.IsNullOrWhiteSpace(_options.PublishableKey))
        {
            return null;
        }

        if (!Uri.TryCreate(_options.Url, UriKind.Absolute, out _))
        {
            _logger.LogWarning("Supabase URL is invalid: {SupabaseUrl}", _options.Url);
            return null;
        }

        var client = new global::Supabase.Client(
            _options.Url,
            _options.PublishableKey,
            new global::Supabase.SupabaseOptions
            {
                AutoConnectRealtime = false,
                AutoRefreshToken = false
            });

        await client.InitializeAsync();
        cancellationToken.ThrowIfCancellationRequested();
        return client;
    }

    private static string? ReadMetadataString(
        IDictionary<string, object>? metadata,
        params string[] keys)
    {
        if (metadata is null || keys.Length == 0)
        {
            return null;
        }

        foreach (var key in keys)
        {
            if (!metadata.TryGetValue(key, out var value) || value is null)
            {
                continue;
            }

            var candidate = value switch
            {
                string stringValue => stringValue,
                JsonElement { ValueKind: JsonValueKind.String } jsonElement => jsonElement.GetString(),
                _ => value.ToString()
            };

            if (!string.IsNullOrWhiteSpace(candidate))
            {
                return candidate.Trim();
            }
        }

        return null;
    }

    private static SupabasePasswordSignUpMetadata CreateImportedWordPressUserMetadata(WordPressImportedUser importedUser)
    {
        var importedDisplayName = importedUser.DisplayName;
        if (string.IsNullOrWhiteSpace(importedDisplayName))
        {
            importedDisplayName = $"{importedUser.FirstName} {importedUser.LastName}".Trim();
        }

        return new SupabasePasswordSignUpMetadata(
            FirstName: importedUser.FirstName,
            LastName: importedUser.LastName,
            DisplayName: string.IsNullOrWhiteSpace(importedDisplayName) ? null : importedDisplayName,
            FullName: string.IsNullOrWhiteSpace(importedDisplayName) ? null : importedDisplayName,
            MobileNumber: importedUser.MobileNumber);
    }

    private static string CreateTemporaryPassword()
    {
        var randomBytes = RandomNumberGenerator.GetBytes(32);
        return $"{Convert.ToHexString(randomBytes)}aA1!";
    }

    private static IReadOnlyList<AdminUserListItem> ReadAdminUsers(string responseBody)
    {
        if (string.IsNullOrWhiteSpace(responseBody))
        {
            return Array.Empty<AdminUserListItem>();
        }

        try
        {
            using var document = JsonDocument.Parse(responseBody);
            var root = document.RootElement;
            var usersElement = root.ValueKind == JsonValueKind.Array
                ? root
                : root.TryGetProperty("users", out var usersProperty) && usersProperty.ValueKind == JsonValueKind.Array
                    ? usersProperty
                    : default;

            if (usersElement.ValueKind != JsonValueKind.Array)
            {
                return Array.Empty<AdminUserListItem>();
            }

            var users = new List<AdminUserListItem>();
            foreach (var userElement in usersElement.EnumerateArray())
            {
                var id = ReadStringProperty(userElement, "id");
                var email = ReadStringProperty(userElement, "email");
                if (!string.IsNullOrWhiteSpace(id) && !string.IsNullOrWhiteSpace(email))
                {
                    users.Add(new AdminUserListItem(id, email));
                }
            }

            return users;
        }
        catch (JsonException)
        {
            return Array.Empty<AdminUserListItem>();
        }
    }

    private static string? ReadStringProperty(JsonElement element, string propertyName) =>
        element.TryGetProperty(propertyName, out var property) && property.ValueKind == JsonValueKind.String
            ? property.GetString()
            : null;

    private sealed record SupabasePasswordSignInRequest(string Email, string Password);
    private sealed record SupabaseAppleIdTokenRequest(
        string Provider,
        [property: JsonPropertyName("id_token")] string IdentityToken,
        string Nonce);
    private sealed record SupabasePasswordSignUpRequest(string Email, string Password, SupabasePasswordSignUpMetadata? Data = null);
    private sealed record SupabasePasswordRecoveryRequest(
        string Email,
        [property: JsonPropertyName("redirect_to")] string RedirectTo);
    private sealed record SupabaseAdminGenerateLinkRequest(
        string Type,
        string Email,
        [property: JsonPropertyName("redirect_to")] string RedirectTo);
    private sealed record SupabaseAdminGenerateLinkResponse(
        [property: JsonPropertyName("action_link")] string? ActionLink);
    private sealed record SupabaseTokenHashVerifyRequest(
        string Type,
        [property: JsonPropertyName("token_hash")] string TokenHash);
    private sealed record SupabasePasswordUpdateRequest(string Password);
    private sealed record SupabaseEmailUpdateRequest(string Email);
    private sealed record SupabaseRefreshTokenRequest([property: JsonPropertyName("refresh_token")] string RefreshToken);
    private sealed record SupabaseAdminCreateUserRequest(
        string Email,
        string Password,
        [property: JsonPropertyName("email_confirm")] bool EmailConfirm,
        [property: JsonPropertyName("user_metadata")] SupabasePasswordSignUpMetadata? UserMetadata);
    private sealed record SupabaseAdminPasswordUpdateRequest(string Password);
    private sealed record AdminUserListItem(string Id, string Email);
    private sealed record AdminUserIdLookupResult(bool IsSuccess, string? UserId, string? ErrorMessage)
    {
        public static AdminUserIdLookupResult Success(string userId) => new(true, userId, null);

        public static AdminUserIdLookupResult Failure(string errorMessage) => new(false, null, errorMessage);
    }
    private sealed record SupabasePasswordSignUpMetadata(
        string? FirstName,
        string? LastName,
        string? DisplayName,
        string? FullName,
        string? MobileNumber,
        [property: JsonPropertyName("referral_code")] string? ReferralCode = null);
    private sealed record ImportedPasswordResetMigrationResult(
        bool IsSuccess,
        long? WordPressUserId,
        string? ErrorMessage)
    {
        public static ImportedPasswordResetMigrationResult Success(long? wordpressUserId) =>
            new(true, wordpressUserId, null);

        public static ImportedPasswordResetMigrationResult Failure(string errorMessage) =>
            new(false, null, errorMessage);
    }

    private sealed record PasswordUpdateAttemptResult(
        bool IsSuccess,
        string? UserEmail,
        string? ErrorMessage,
        bool ShouldRefreshSession)
    {
        public static PasswordUpdateAttemptResult Success(string? userEmail) =>
            new(true, userEmail, null, false);

        public static PasswordUpdateAttemptResult Failure(string errorMessage, bool shouldRefreshSession) =>
            new(false, null, errorMessage, shouldRefreshSession);
    }

    private sealed record RefreshedSessionResult(
        bool IsSuccess,
        string? AccessToken,
        string? RefreshToken,
        string? UserEmail,
        string? ErrorMessage)
    {
        public static RefreshedSessionResult Success(
            string accessToken,
            string? refreshToken,
            string? userEmail) =>
            new(true, accessToken, refreshToken, userEmail, null);

        public static RefreshedSessionResult Failure(string errorMessage) =>
            new(false, null, null, null, errorMessage);
    }

    private sealed record AuthenticatedSessionResult(
        bool IsSuccess,
        string? AccessToken,
        string? RefreshToken,
        string? UserEmail,
        string? ErrorMessage)
    {
        public static AuthenticatedSessionResult Success(
            string accessToken,
            string? refreshToken,
            string? userEmail) =>
            new(true, accessToken, refreshToken, userEmail, null);

        public static AuthenticatedSessionResult Failure(string errorMessage) =>
            new(false, null, null, null, errorMessage);
    }

    private sealed record EmailChangeAttemptResult(bool IsSuccess, string? ErrorMessage)
    {
        public static EmailChangeAttemptResult Success() => new(true, null);

        public static EmailChangeAttemptResult Failure(string errorMessage) => new(false, errorMessage);
    }

    private sealed record AuthenticatedUserLookupResult(
        bool IsSuccess,
        string? UserEmail,
        string? ErrorMessage,
        bool ShouldRefreshSession)
    {
        public static AuthenticatedUserLookupResult Success(string? userEmail) =>
            new(true, userEmail, null, false);

        public static AuthenticatedUserLookupResult Failure(string errorMessage, bool shouldRefreshSession) =>
            new(false, null, errorMessage, shouldRefreshSession);
    }

    private sealed record SessionResponse(string? AccessToken, string? RefreshToken, string? UserEmail);
}
