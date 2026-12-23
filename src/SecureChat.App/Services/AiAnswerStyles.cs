namespace SecureChat.App.Services;

/// <summary>Стиль ответа AI-чата: подсказка модели и локализованное название.</summary>
public sealed record AiAnswerStyleOption(string Id, string LabelKey, string DefaultLabel, string Instruction);

public static class AiAnswerStyles
{
    public const string DefaultId = "default";

    public static readonly IReadOnlyList<AiAnswerStyleOption> All = new[]
    {
        new AiAnswerStyleOption(DefaultId, "ai_style_default", "Обычный", string.Empty),
        new AiAnswerStyleOption("concise", "ai_style_concise", "Кратко",
            "Отвечай кратко и по существу: 1–3 коротких предложения, без вступлений и повторов."),
        new AiAnswerStyleOption("detailed", "ai_style_detailed", "Подробно",
            "Отвечай подробно и структурированно: раскрой суть, приведи примеры и важные детали."),
        new AiAnswerStyleOption("bullets", "ai_style_bullets", "По пунктам",
            "Оформляй ответ списком коротких пунктов с маркерами; каждый пункт — одна законченная мысль."),
        new AiAnswerStyleOption("business", "ai_style_business", "Деловой",
            "Отвечай в официально-деловом тоне: чётко, нейтрально, без разговорных выражений и эмодзи."),
        new AiAnswerStyleOption("friendly", "ai_style_friendly", "Дружелюбный",
            "Отвечай тепло и дружелюбно, простым языком, с лёгкой поддержкой собеседника.")
    };

    public static AiAnswerStyleOption Find(string? id) =>
        All.FirstOrDefault(item => string.Equals(item.Id, id, StringComparison.OrdinalIgnoreCase)) ?? All[0];

    public static string DisplayName(string? id)
    {
        var option = Find(id);
        return Loc.T(option.LabelKey, option.DefaultLabel);
    }
}
