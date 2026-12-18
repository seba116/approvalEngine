using Number = Approval.FieldValue.Number;
using Text = Approval.FieldValue.Text;
using Flag = Approval.FieldValue.Boolean;

namespace Approval.Analysis;

/// <summary>
/// A field can only be compared to constants. Each endpoint and each nonempty open
/// interval therefore needs one representative. Absence is separate from all values.
/// </summary>
public sealed class ConstraintField
{
    private readonly FieldValue[] values;

    private ConstraintField(CriteriaFieldDomain field, FieldValue[] ordered)
    {
        Key = field.Key;
        Required = field.RequiredInContext;
        values = ordered;
        Values = Array.AsReadOnly(ordered);
    }

    public string Key { get; }
    public bool Required { get; }
    public IReadOnlyList<FieldValue> Values { get; }

    private static readonly IComparer<FieldValue> Order = Comparer<FieldValue>.Create((a, b) => (a, b) switch
    {
        (Number x, Number y) => x.Value.CompareTo(y.Value),
        (Text x, Text y) => StringComparer.Ordinal.Compare(x.Value, y.Value),
        (Flag x, Flag y) => x.Value.CompareTo(y.Value),
        _ => throw new ArgumentException("Incompatible scalar kinds.")
    });

    public int RankOf(FieldValue constant)
    {
        var index = Array.BinarySearch(values, constant, Order);
        return index >= 0 ? index : throw new ArgumentException("Missing comparison boundary.");
    }

    internal static ConstraintField? Create(CriteriaFieldDomain field, IEnumerable<FieldValue> constants)
    {
        var ordered = new SortedSet<FieldValue>(Order);
        if (field.Options.Count > 0)
        {
            // Keep a valid source spelling even when different options compare equal.
            foreach (var option in field.Options)
            {
                FieldValue? value = field.Kind switch
                {
                    FieldKind.Number => ParseOption(option),
                    FieldKind.String => new Text(option),
                    FieldKind.Boolean when option == bool.TrueString => new Flag(true),
                    FieldKind.Boolean when option == bool.FalseString => new Flag(false),
                    _ => null
                };
                if (value is null) return null;
                ordered.Add(value);
            }
        }
        else if (field.Kind == FieldKind.Boolean)
        {
            ordered.Add(new Flag(false));
            ordered.Add(new Flag(true));
        }
        else
        {
            // The domain minimum covers the initial interval. After each endpoint,
            // its successor represents the next interval or coincides with the next endpoint.
            ordered.Add(field.Kind == FieldKind.Number ? new Number(decimal.MinValue) : new Text(""));
            foreach (var constant in constants)
            {
                ordered.Add(constant);
                if (constant is Number number && DecimalDomain.Next(number.Value) is decimal successor)
                    ordered.Add(new Number(successor));
                if (constant is Text text)
                    ordered.Add(new Text(text.Value + '\0'));
            }
        }
        return new ConstraintField(field, ordered.ToArray());
    }

    private static Number? ParseOption(string option)
    {
        try { return Number.Parse(option); }
        catch (Exception error) when (error is FormatException or OverflowException) { return null; }
    }
}
