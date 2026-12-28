using System.IdentityModel.Tokens.Jwt;
using System.Security.Cryptography;
using Microsoft.IdentityModel.Tokens;
using TaskApi.Data;
using TaskApi.Features.Members;
using TaskApi.Features.Tasks;
using TaskApi.Infrastructure;

namespace TaskApi.Tests;

public class SecurityTests
{
    [Theory]
    [InlineData(Role.Owner, null, true, true, true, true)]
    [InlineData(Role.Admin, null, true, true, true, false)]
    [InlineData(Role.Member, Role.Member, true, true, false, false)]
    [InlineData(Role.Member, Role.Viewer, true, false, false, false)]
    [InlineData(Role.Viewer, Role.Member, true, false, false, false)]
    [InlineData(Role.Viewer, Role.Viewer, true, false, false, false)]
    [InlineData(Role.Member, null, false, false, false, false)]
    [InlineData(Role.Viewer, null, false, false, false, false)]
    public void ProjectRolesAreCapped(Role organization, Role? project, bool read, bool write, bool manage, bool delete)
    {
        var access = new Access(Guid.NewGuid(), organization, project, true);
        Assert.Equal(read, access.Allows(Permission.Read));
        Assert.Equal(write, access.Allows(Permission.Write));
        Assert.Equal(manage, access.Allows(Permission.Manage));
        Assert.Equal(delete, access.Allows(Permission.DeleteOrganization));
        Assert.False(access.Allows((Permission)999));
    }

    [Theory]
    [InlineData(Role.Admin, Role.Member, Role.Admin)]
    [InlineData(Role.Admin, Role.Admin, Role.Member)]
    [InlineData(Role.Owner, Role.Owner, null)]
    [InlineData(Role.Member, null, Role.Viewer)]
    [InlineData(Role.Owner, Role.Viewer, Role.Owner)]
    public void CannotEscalate(Role role, Role? from, Role? to) =>
        Assert.Throws<ApiError>(() => MemberRules.CheckRoleChange(new Access(Guid.NewGuid(), role, null, false), from, to));

    [Theory]
    [InlineData("valid", true)]
    [InlineData("issuer", false)]
    [InlineData("audience", false)]
    [InlineData("expiration", false)]
    [InlineData("signer", false)]
    [InlineData("algorithm", false)]
    public void ValidatesTokenContract(string scenario, bool valid)
    {
        using var key = RSA.Create(2048);
        using var other = RSA.Create(2048);
        var parameters = Authentication.Parameters("https://issuer.example", "task-api");
        parameters.IssuerSigningKey = new RsaSecurityKey(key);
        var now = DateTime.UtcNow;
        var token = new JwtSecurityToken(scenario == "issuer" ? "https://other.example" : parameters.ValidIssuer,
            scenario == "audience" ? "another-api" : "task-api", notBefore: now.AddMinutes(-10),
            expires: now.AddMinutes(scenario == "expiration" ? -2 : 5),
            signingCredentials: new SigningCredentials(new RsaSecurityKey(scenario == "signer" ? other : key),
                scenario == "algorithm" ? SecurityAlgorithms.RsaSha512 : SecurityAlgorithms.RsaSha256));
        var handler = new JwtSecurityTokenHandler();
        var serialized = handler.WriteToken(token);
        if (valid) Assert.NotNull(handler.ValidateToken(serialized, parameters, out _));
        else Assert.ThrowsAny<SecurityTokenException>(() => handler.ValidateToken(serialized, parameters, out _));
    }

    [Theory]
    [InlineData(0, 25, "newest", false)]
    [InlineData(10001, 1, "newest", false)]
    [InlineData(1, 101, "newest", false)]
    [InlineData(1, 0, "newest", false)]
    [InlineData(1, 100, "oldest", true)]
    [InlineData(1, 25, "title", true)]
    [InlineData(1, 25, "unknown", false)]
    public void ValidatesPaging(int page, int size, string sort, bool valid) =>
        Assert.Equal(valid, new TaskQueryValidator().Validate(new TaskQuery(Page: page, PageSize: size, Sort: sort)).IsValid);

    [Fact]
    public void FeatureSlicesDoNotReferencePeers()
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../..", "src/TaskApi"));
        var source = Directory.GetFiles(root, "*.cs", SearchOption.AllDirectories)
            .Where(f => new[] { "Features", "Data", "Infrastructure" }.Contains(Path.GetRelativePath(root, f).Split(Path.DirectorySeparatorChar)[0]));
        Assert.NotEmpty(source);
        foreach (var file in source)
        {
            var code = File.ReadAllText(file);
            if (Path.GetRelativePath(root, file).StartsWith("Features", StringComparison.Ordinal))
                code = code.Replace("namespace TaskApi.Features." + Directory.GetParent(file)!.Name + ";", "");
            Assert.DoesNotContain("TaskApi.Features.", code);
        }
    }
}
