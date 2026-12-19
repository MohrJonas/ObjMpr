using Mohr.Jonas.ObjMpr;

namespace ObjMpr.Example;

internal sealed record DatabaseTable
{
    public required int Id { init; get; }
    public string? Username { init; get; }
    public string? FirstName { init; get; }
    public string? LastName { init; get; }
    public required string EmailAddress { init; get; }
}

internal sealed record Viewmodel
{
    public required string Username { init; get; }
    public required string DisplayName { init; get; }
    public required string EmailDomainPart { init; get; }
    public required string EmailLocalPart { init; get; }
}

class Program
{
    static void Main(string[] args)
    {
        var mapper = new ObjectMapper<DatabaseTable, Viewmodel>(static configure =>
        {
            configure.UnhandledMemberOptions = UnhandledMemberOptions.ThrowOnUnhandledSourceMember | UnhandledMemberOptions.ThrowOnUnhandledTargetMember;

            configure
                .Bind(
                    static src => src.Username,
                    static dst => dst.Username,
                    "<unknown>"
                )
                .BindConverging(
                    static src => src.FirstName,
                    static src => src.LastName,
                    static dst => dst.DisplayName,
                    (firstName, lastName) => $"{lastName}, {firstName}"
                )
                .BindDiverging(
                    static src => src.EmailAddress,
                    static dst => dst.EmailLocalPart,
                    static dst => dst.EmailDomainPart,
                    static email =>
                    {
                        var parts = email.Split("@");
                        return (parts[0], parts[1]);
                    }
                )
                .Ignore(static src => src.Id);
        });

        var viewmodel = mapper.Map(new DatabaseTable
        {
            EmailAddress = "hello@example.com",
            FirstName = "John",
            LastName = null,
            Id = 0,
            Username = "JohnJohnJohn"
        });
    }
}
