namespace LightTranslate.Core.Translation;

public enum TranslationFailureKind
{
    NotConfigured,
    InvalidConfiguration,
    Unauthorized,
    Billing,
    RateLimited,
    NetworkUnavailable,
    TlsFailure,
    Timeout,
    ServiceUnavailable,
    EmptyResponse,
    InvalidResponse,
    StreamInterrupted,
    Unknown
}
