namespace Passenger.Sql;

/// <summary>A table's column: its name, its type as a script writes it ("nvarchar(50)", "decimal(18, 2)"), whether it
/// takes NULL, numbers itself and is of the primary key, and its default's expression. From a server it carries the
/// name of its default's constraint, which a script must name to drop it.</summary>
public sealed record SqlColumn(string Name, string Type, bool Nullable = true, bool Identity = false, bool PrimaryKey = false, string? Default = null)
{
    public string? DefaultConstraint { get; init; }
}

/// <summary>A table as its designer shows it: where it is, and its columns in their order. From a server it carries the
/// name of its primary key's constraint.</summary>
public sealed record SqlTableDesign(string Schema, string Name, IReadOnlyList<SqlColumn> Columns)
{
    public string? KeyConstraint { get; init; }

    public string Quoted => SqlScripts.Name(Schema, Name);

    public IEnumerable<SqlColumn> Key => Columns.Where(c => c.PrimaryKey);
}

/// <summary>A column in a designer: what it is now, and the name it had in the table as read, null for a new one.</summary>
public sealed record SqlColumnEdit(string? Was, SqlColumn Now);
