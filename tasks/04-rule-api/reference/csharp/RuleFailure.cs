namespace App;

// A failed step (R21). The code and the status travel together; the step index is added by the caller.
sealed class RuleFailure : Exception
{
    public string Code { get; }
    public int Status { get; }

    RuleFailure(string code, int status) : base(code)
    {
        Code = code;
        Status = status;
    }

    public static RuleFailure UnknownObject() => new("unknown-object", 404);
    public static RuleFailure UnknownMember() => new("unknown-member", 404);
    public static RuleFailure NotAProperty() => new("not-a-property", 400);
    public static RuleFailure NotCallable() => new("not-callable", 400);
    public static RuleFailure ReadOnly() => new("read-only", 400);
    public static RuleFailure Arity() => new("arity", 400);
    public static RuleFailure Argument() => new("argument", 400);
    public static RuleFailure Operation() => new("operation", 422);
}
