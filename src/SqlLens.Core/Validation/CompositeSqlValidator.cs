namespace SqlLens.Core.Validation;

/// <summary>Runs validators in order and stops at the first one that rejects the SQL.</summary>
public sealed class CompositeSqlValidator(params ISqlValidator[] validators) : ISqlValidator
{
    public ValidationResult Validate(string sql)
    {
        foreach (var v in validators)
        {
            var result = v.Validate(sql);
            if (!result.IsValid) return result;
        }
        return ValidationResult.Valid;
    }
}
