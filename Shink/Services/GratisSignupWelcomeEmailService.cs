namespace Shink.Services;

public interface IGratisAccountWelcomeSender
{
    Task SendGratisAccountWelcomeAsync(string email, string? firstName, CancellationToken cancellationToken);
}

public sealed class GratisSignupWelcomeEmailService(
    ISubscriptionLedgerService ledger,
    IGratisAccountWelcomeSender welcome,
    IGratisSubscriberEmailSequenceService emails,
    ILogger<GratisSignupWelcomeEmailService> logger)
{
    public async Task TryStartAsync(
        string email,
        bool marketingConsent,
        bool isNewGratisAccount,
        string? firstName,
        string? lastName,
        CancellationToken cancellationToken = default)
    {
        if (!isNewGratisAccount)
        {
            return;
        }

        try
        {
            if (await ledger.HasActivePaidSubscriptionAsync(email, cancellationToken))
            {
                return;
            }

            await welcome.SendGratisAccountWelcomeAsync(email, firstName, cancellationToken);
            if (!marketingConsent)
            {
                return;
            }

            var result = await emails.TryStartAsync(email, firstName, lastName, cancellationToken);
            if (result == GratisSubscriberSequenceStartResult.Failed)
            {
                logger.LogWarning("Free signup email processing failed; authentication remains successful.");
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Free signup email processing failed; authentication remains successful.");
        }
    }
}
