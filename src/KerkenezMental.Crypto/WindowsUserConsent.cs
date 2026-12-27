using Windows.Security.Credentials.UI;

namespace KerkenezMental.Crypto;

public enum UserConsentOutcome
{
    Verified,
    Canceled,
    DeviceNotPresent,
    NotConfiguredForUser,
    DisabledByPolicy,
    RetriesExhausted,
    Error
}

public sealed record UserConsentResult(UserConsentOutcome Outcome, string? Message = null)
{
    public bool IsVerified => Outcome == UserConsentOutcome.Verified;
}

public interface IUserConsentGate
{
    Task<UserConsentResult> RequestVerificationAsync(string message, CancellationToken cancellationToken = default);
}

/// <summary>
/// Interactive Windows Hello / PIN verification gate used in Standard Mode before opening
/// Settings -> Sensitive -> Raw Inputs. Note: UserConsentVerifier provides interactive user
/// presence verification rather than symmetric key storage; OpSec Mode provides full
/// same-user process isolation via Argon2id key wrapping.
/// </summary>
public sealed class WindowsHelloConsentGate : IUserConsentGate
{
    public async Task<UserConsentResult> RequestVerificationAsync(string message, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            var availability = await UserConsentVerifier.CheckAvailabilityAsync();
            if (availability != UserConsentVerifierAvailability.Available)
            {
                return availability switch
                {
                    UserConsentVerifierAvailability.DeviceNotPresent => new UserConsentResult(UserConsentOutcome.DeviceNotPresent, "Windows Hello device not present."),
                    UserConsentVerifierAvailability.NotConfiguredForUser => new UserConsentResult(UserConsentOutcome.NotConfiguredForUser, "Windows Hello is not configured for this user."),
                    UserConsentVerifierAvailability.DisabledByPolicy => new UserConsentResult(UserConsentOutcome.DisabledByPolicy, "Windows Hello is disabled by policy."),
                    _ => new UserConsentResult(UserConsentOutcome.Error, $"Windows Hello unavailable ({availability}).")
                };
            }

            cancellationToken.ThrowIfCancellationRequested();
            var verification = await UserConsentVerifier.RequestVerificationAsync(message);
            return verification switch
            {
                UserConsentVerificationResult.Verified => new UserConsentResult(UserConsentOutcome.Verified),
                UserConsentVerificationResult.Canceled => new UserConsentResult(UserConsentOutcome.Canceled, "Verification canceled."),
                UserConsentVerificationResult.DeviceNotPresent => new UserConsentResult(UserConsentOutcome.DeviceNotPresent, "Windows Hello device not present."),
                UserConsentVerificationResult.NotConfiguredForUser => new UserConsentResult(UserConsentOutcome.NotConfiguredForUser, "Windows Hello is not configured for this user."),
                UserConsentVerificationResult.DisabledByPolicy => new UserConsentResult(UserConsentOutcome.DisabledByPolicy, "Windows Hello is disabled by policy."),
                UserConsentVerificationResult.RetriesExhausted => new UserConsentResult(UserConsentOutcome.RetriesExhausted, "Too many failed verification attempts."),
                _ => new UserConsentResult(UserConsentOutcome.Error, $"Verification failed ({verification}).")
            };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new UserConsentResult(UserConsentOutcome.Error, ex.Message);
        }
    }
}
