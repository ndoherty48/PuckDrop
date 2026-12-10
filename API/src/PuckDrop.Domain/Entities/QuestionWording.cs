namespace PuckDrop.Domain.Entities;

/// <summary>
/// The rules a question's wording - its text and its options' text - must meet, whether the
/// question is being added or reworded, so a rewording can never produce a question that couldn't
/// have been added.
/// </summary>
public static class QuestionWording
{
    /// <summary>
    /// The fewest options a question can be added with. A rewording never changes how many options
    /// there are, so it isn't checked there.
    /// </summary>
    public const int MinimumOptions = 2;

    /// <summary>
    /// Validates and trims a question's text and its options' text, in the order given.
    /// </summary>
    /// <exception cref="ArgumentException">
    /// Thrown if the question or any option is blank, or two options are the same (ignoring case).
    /// </exception>
    public static (string Text, IReadOnlyList<string> OptionTexts) Normalise(
        string text, IReadOnlyList<string> optionTexts)
    {
        if (string.IsNullOrWhiteSpace(text))
            throw new ArgumentException("A question needs some text.", nameof(text));

        var trimmedOptions = new List<string>(optionTexts.Count);
        foreach (var optionText in optionTexts)
        {
            if (string.IsNullOrWhiteSpace(optionText))
                throw new ArgumentException("Every option needs some text.", nameof(optionTexts));

            trimmedOptions.Add(optionText.Trim());
        }

        var duplicate = trimmedOptions
            .GroupBy(o => o, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault(g => g.Count() > 1);
        if (duplicate is not null)
            throw new ArgumentException($"Two options both say “{duplicate.Key}”.", nameof(optionTexts));

        return (text.Trim(), trimmedOptions);
    }

    /// <summary>
    /// Validates a new question's wording: <see cref="Normalise"/>, plus at least
    /// <see cref="MinimumOptions"/> options.
    /// </summary>
    /// <exception cref="ArgumentException">Thrown if the wording breaks any rule.</exception>
    public static (string Text, IReadOnlyList<string> OptionTexts) NormaliseNew(
        string text, IReadOnlyList<string> optionTexts)
    {
        if (optionTexts.Count < MinimumOptions)
            throw new ArgumentException($"A question needs at least {MinimumOptions} options.", nameof(optionTexts));

        return Normalise(text, optionTexts);
    }

    /// <summary>
    /// Rewords a question and its options in place: their text changes, and nothing else - not
    /// their ids, order or the correct option - so every pick already made stands as made.
    /// </summary>
    /// <param name="question">The question to reword.</param>
    /// <param name="options">All of the question's current options.</param>
    /// <param name="text">The question's new text.</param>
    /// <param name="optionTexts">New text for every option, keyed by option id - exactly the
    /// question's current options, no more and no fewer.</param>
    /// <exception cref="ArgumentException">
    /// Thrown if the options given aren't exactly the question's options, or the wording breaks
    /// any rule.
    /// </exception>
    public static void Reword(
        Question question,
        IReadOnlyList<Option> options,
        string text,
        IReadOnlyDictionary<string, string> optionTexts)
    {
        if (options.Any(o => o.QuestionId != question.QuestionId))
            throw new ArgumentException("Every option must belong to the question being reworded.", nameof(options));

        var currentIds = options.Select(o => o.OptionId).ToHashSet();
        if (!currentIds.SetEquals(optionTexts.Keys))
            throw new ArgumentException(
                "A rewording must give new text for exactly the question's existing options - "
                + "adding, removing or replacing an option isn't a rewording.",
                nameof(optionTexts));

        var ordered = options.OrderBy(o => o.SortOrder).ToList();
        var (normalisedText, normalisedOptions) = Normalise(text, ordered.Select(o => optionTexts[o.OptionId]).ToList());

        question.Text = normalisedText;
        for (var i = 0; i < ordered.Count; i++)
            ordered[i].Text = normalisedOptions[i];
    }
}
