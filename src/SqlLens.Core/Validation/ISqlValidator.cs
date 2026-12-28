namespace SqlLens.Core.Validation;

public sealed record ValidationResult(bool IsValid, IReadOnlyList<string> Errors)
{
    public static ValidationResult Valid { get; } = new(true, []);
    public static ValidationResult Invalid(params string[] errors) => new(false, errors);
}

public interface ISqlValidator
{
    ValidationResult Validate(string sql);
}
