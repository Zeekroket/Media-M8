namespace MediaM8;

// Independent of WinForms so button and dismissal semantics can be regression tested.
internal enum MessageChoices { Ok, OkCancel, YesNo }
internal enum MessageChoice { Ok, Cancel, Yes, No }

internal sealed record MessageDialogPolicy(MessageChoice First, MessageChoice? Second,
    MessageChoice Default, MessageChoice? Dismiss)
{
    public static MessageDialogPolicy Create(MessageChoices choices, bool secondDefault)
    {
        var (first, second, dismiss) = choices switch
        {
            MessageChoices.Ok => (MessageChoice.Ok, (MessageChoice?)null, (MessageChoice?)MessageChoice.Ok),
            MessageChoices.OkCancel => (MessageChoice.Ok, (MessageChoice?)MessageChoice.Cancel, (MessageChoice?)MessageChoice.Cancel),
            MessageChoices.YesNo => (MessageChoice.Yes, (MessageChoice?)MessageChoice.No, (MessageChoice?)null),
            _ => throw new ArgumentOutOfRangeException(nameof(choices))
        };

        return new(first, second, secondDefault && second is { } alternative ? alternative : first, dismiss);
    }
}
