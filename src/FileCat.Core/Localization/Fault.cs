// l10n-file: technical (the localization runtime itself: names of an exception's data entries)
using System.Reflection;
using System.Text;

namespace FileCat.Core.Localization;

/// <summary>
/// Exceptions that carry a text of FileCat's. The message is in the language of the interface, so what is shown needs nothing
/// more; the text itself goes along, so that a log is in English whatever that language is.
/// </summary>
public static class Fault
{
    /// <summary>The entry of <see cref="Exception.Data"/> that holds the text.</summary>
    public const string DataKey = "FileCat.Text";

    /// <exception cref="MissingMethodException">
    /// The type has no public constructor for a message alone. Create it with its own, and use <see cref="Attach"/>.
    /// </exception>
    public static TException New<TException>(LocalizedText text) where TException : Exception =>
        Attach((TException)Made<TException>.WithMessage.Invoke(text.ToString()), text);

    /// <exception cref="MissingMethodException">The type has no public constructor for a message and an inner exception.</exception>
    public static TException New<TException>(LocalizedText text, Exception? inner) where TException : Exception =>
        Attach((TException)Made<TException>.WithInner.Invoke(text.ToString(), inner), text);

    /// <summary>Gives an exception the text that its message was made from.</summary>
    public static TException Attach<TException>(TException exception, LocalizedText text) where TException : Exception
    {
        // The runtime's own shared exceptions take nothing.
        if (!exception.Data.IsReadOnly) exception.Data[DataKey] = text;
        return exception;
    }

    /// <summary>Gives an exception the reason that a caller decides by. One of FileCat's own types has a property for it instead.</summary>
    public static void SetReason<TReason>(Exception error, TReason reason) where TReason : struct, Enum
    {
        if (!error.Data.IsReadOnly) error.Data[ReasonKey<TReason>()] = reason;
    }

    /// <summary>The reason that an exception or one inside it carries. Without one it is the first member.</summary>
    public static TReason Reason<TReason>(Exception error) where TReason : struct, Enum
    {
        string key = ReasonKey<TReason>();
        return In(error) ?? default;

        TReason? In(Exception exception)
        {
            if (exception.Data[key] is TReason reason) return reason;
            IEnumerable<Exception> inside = exception is AggregateException several ? several.InnerExceptions
                : exception.InnerException is { } inner ? [inner] : [];
            return inside.Select(In).FirstOrDefault(found => found is not null);
        }
    }

    private static string ReasonKey<TReason>() => "FileCat.Reason." + typeof(TReason).Name;

    /// <summary>An exception's message for a log.</summary>
    public static string English(Exception exception)
    {
        if (LocalizedText.Of(exception) is { } text) return text.ToEnglish();
        if (exception is not AggregateException { InnerExceptions: var inner }) return exception.Message;

        // The runtime ends the message with those of the inner exceptions.
        string message = exception.Message, shown = string.Concat(inner.Select(e => $" ({e.Message})"));
        return message.EndsWith(shown, StringComparison.Ordinal) ? message[..^shown.Length] + string.Concat(inner.Select(e => $" ({English(e)})")) : message;
    }

    /// <summary>What <see cref="Exception.ToString"/> gives, with the messages for a log.</summary>
    public static string EnglishDetails(Exception exception)
    {
        var details = new StringBuilder();
        Append(details, exception);
        return details.ToString();
    }

    private static void Append(StringBuilder details, Exception exception)
    {
        details.Append(exception.GetType());
        if (English(exception) is { Length: > 0 } message) details.Append(": ").Append(message);
        if (exception is AggregateException several)
        {
            foreach (var (number, inner) in several.InnerExceptions.Index()) AppendInner($"(Inner Exception #{number}) ", inner);
        }
        else if (exception.InnerException is { } inner) AppendInner("", inner);
        if (exception.StackTrace is { } trace) details.AppendLine().Append(trace);

        void AppendInner(string which, Exception inner)
        {
            details.AppendLine().Append(" ---> ").Append(which);
            Append(details, inner);
            details.AppendLine().Append("   --- End of inner exception stack trace ---");
        }
    }

    /// <summary>The two constructors of a type, looked up once.</summary>
    private static class Made<TException> where TException : Exception
    {
        private static ConstructorInvoker? s_withMessage, s_withInner;

        public static ConstructorInvoker WithMessage => s_withMessage ??= Constructor(typeof(string));
        public static ConstructorInvoker WithInner => s_withInner ??= Constructor(typeof(string), typeof(Exception));

        private static ConstructorInvoker Constructor(params Type[] parameters) =>
            typeof(TException).GetConstructor(parameters) is { } constructor
                ? ConstructorInvoker.Create(constructor)
                : throw new MissingMethodException($"{typeof(TException)} has no public constructor ({string.Join(", ", parameters.Select(p => p.Name))}).");
    }
}
