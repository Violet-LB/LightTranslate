namespace LightTranslate.Core.Text;

public sealed record SelectionEvaluation(
    string Text,
    bool ShouldOfferTranslation,
    bool ExceedsTranslationLimit,
    SelectionRejectionReason RejectionReason);

