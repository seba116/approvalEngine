using System.Globalization;

namespace Approval;

public abstract record FieldValue
{
    private FieldValue() { }

    public abstract FieldKind Kind { get; }
    internal abstract string OptionText { get; }

    public sealed record Number : FieldValue
    {
        public Number(decimal value) : this(value, null) { }

        private Number(decimal value, string? sourceText)
        {
            Value = value;
            SourceText = sourceText;
        }

        public decimal Value { get; }
        public override FieldKind Kind => FieldKind.Number;
        // Existing schema options are strings and can distinguish 1.00 from 1.
        public string? SourceText { get; }
        internal override string OptionText => SourceText ?? Value.ToString(CultureInfo.InvariantCulture);

        public static Number Parse(string sourceText) =>
            new(decimal.Parse(sourceText, NumberStyles.Float, CultureInfo.InvariantCulture), sourceText);
    }

    public sealed record Text(string Value) : FieldValue
    {
        public override FieldKind Kind => FieldKind.String;
        internal override string OptionText => Value;
    }

    public sealed record Boolean(bool Value) : FieldValue
    {
        public override FieldKind Kind => FieldKind.Boolean;
        internal override string OptionText => Value.ToString();
    }
}
