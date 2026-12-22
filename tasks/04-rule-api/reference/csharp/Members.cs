namespace App;

// The five types of R2. A value is held as: long, decimal, string, bool, string[] or null.
enum Kind { Integer, Decimal, Text, Boolean, TextList }

readonly record struct TypeSpec(Kind Kind, bool Nullable)
{
    public static readonly TypeSpec Int = new(Kind.Integer, false);
    public static readonly TypeSpec IntOrNull = new(Kind.Integer, true);
    public static readonly TypeSpec Dec = new(Kind.Decimal, false);
    public static readonly TypeSpec Str = new(Kind.Text, false);
    public static readonly TypeSpec StrOrNull = new(Kind.Text, true);
    public static readonly TypeSpec Bool = new(Kind.Boolean, false);
}

sealed record Param(string Name, TypeSpec Type);

abstract class Member
{
    public string Name { get; }
    protected Member(string name) => Name = name;
}

sealed class PropertyMember : Member
{
    public TypeSpec Type { get; }
    public Func<object?> Get { get; }
    // null for a read-only property
    public Action<object?>? Set { get; }

    public PropertyMember(string name, TypeSpec type, Func<object?> get, Action<object?>? set) : base(name)
    {
        Type = type;
        Get = get;
        Set = set;
    }

    public bool ReadOnly => Set is null;
}

sealed class OperationMember : Member
{
    public Param[] Params { get; }
    public Func<object?[], object?> Run { get; }

    public OperationMember(string name, Param[] ps, Func<object?[], object?> run) : base(name)
    {
        Params = ps;
        Run = run;
    }
}

// One object of the registry. Its members are an ordinal dictionary: a name that is not a key is no member (R4, R5, R16).
abstract class RegistryObject
{
    public string Name { get; }
    public string TypeName { get; }
    public long Id { get; }
    // in the order of the table of the type
    public List<Member> Ordered { get; } = new();
    public Dictionary<string, Member> Members { get; } = new(StringComparer.Ordinal);

    protected RegistryObject(string name, string typeName, long id)
    {
        Name = name;
        TypeName = typeName;
        Id = id;
        AddProperty("id", TypeSpec.Int, () => Id, null);
    }

    protected void AddProperty(string name, TypeSpec type, Func<object?> get, Action<object?>? set)
        => Add(new PropertyMember(name, type, get, set));

    protected void AddOperation(string name, Param[] ps, Func<object?[], object?> run)
        => Add(new OperationMember(name, ps, run));

    void Add(Member m)
    {
        Ordered.Add(m);
        Members.Add(m.Name, m);
    }
}
