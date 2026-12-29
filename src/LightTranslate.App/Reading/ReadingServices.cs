using LightTranslate.Core.Documents;
using LightTranslate.Infrastructure.Documents;
using LightTranslate.Infrastructure.Reading;
using LightTranslate.Infrastructure.Settings;
using LightTranslate.Infrastructure.Translation;

namespace LightTranslate.App;

// 所有长任务都在开始时取一次最新的设置。打开文档不会触发翻译。
internal sealed record ReadingServices(
    DocumentTranslator Translator,
    IDocumentPageRenderer Renderer,
    IDocumentExportService Exporter,
    ReadingAssistant Assistant,
    Func<TranslationServiceOptions> Options,
    Func<ApplicationSettings> Settings,
    Func<int> VocabularyCount,
    Action<string> LaunchTool,
    bool LocalOnly = false,
    string? CoverPreferencePath = null,
    StudyLibrary? Library = null,
    Action<string>? CopyText = null);
