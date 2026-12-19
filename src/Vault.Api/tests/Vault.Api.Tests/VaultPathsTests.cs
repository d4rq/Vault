using Vault.Api.Core.Entities;
using Vault.Api.Core.Exceptions;
using Vault.Api.Infrastructure.Services;
using Xunit;

namespace Vault.Api.Tests;

public sealed class VaultPathsTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(".")]
    [InlineData("..")]
    [InlineData("-team")]
    [InlineData("Team")]
    [InlineData("team west")]
    [InlineData("café")]
    [InlineData("team/ops")]
    [InlineData("team%2fops")]
    public void NamesRejectAmbiguousIdentifiers(string? name)
    {
        Assert.False(VaultPaths.IsName(name));
        Assert.Equal(AccessError.Invalid, Assert.Throws<AccessException>(() => VaultPaths.Name(name!)).Error);
    }

    [Fact]
    public void NameAndPathLengthLimitsAreInclusive()
    {
        var segment = new string('a', 64);
        var longPath = string.Join('/', Enumerable.Repeat(segment, 7)) + "/" + new string('b', 57);
        Assert.Equal(512, longPath.Length);
        Assert.True(VaultPaths.IsName(segment));
        Assert.False(VaultPaths.IsName(segment + "a"));
        Assert.True(VaultPaths.IsName("1.team_ops-west"));
        Assert.True(VaultPaths.IsPath(longPath));
        Assert.False(VaultPaths.IsPath(longPath + "b"));
    }

    [Theory]
    [InlineData("*", true)]
    [InlineData("kv/team/*", true)]
    [InlineData("kv/team/item", true)]
    [InlineData("kv/*/item", false)]
    [InlineData("kv/*/*", false)]
    [InlineData("kv/team*", false)]
    [InlineData("/kv/team", false)]
    [InlineData("kv//team", false)]
    [InlineData("kv/../team", false)]
    public void PolicyPatternsAcceptOnlyWholePathsAndTrailingWildcards(string path, bool expected) =>
        Assert.Equal(expected, VaultPaths.IsPolicyPath(path));

    [Theory]
    [InlineData("kv/team/item", Capability.Read, true)]
    [InlineData("kv/team/sub/item", Capability.Read, true)]
    [InlineData("kv/team-other/item", Capability.Read, false)]
    [InlineData("kv/team", Capability.Read, false)]
    [InlineData("kv/team", Capability.List, true)]
    [InlineData("kv", Capability.List, false)]
    [InlineData("kv/team/item", Capability.Update, false)]
    [InlineData("kv/team", Capability.List | Capability.Read, false)]
    public void PrefixRulesRespectSegmentBoundariesAndRequestedCapability(string path, Capability capability, bool expected) =>
        Assert.Equal(expected, VaultPaths.Allows([new("kv/team/*", Capability.List | Capability.Read)], path, capability));

    [Fact]
    public void ExactRulesAndWildcardCapabilitiesDoNotImplyOtherOperations()
    {
        PolicyRule[] rules = [new("kv/team", Capability.Read), new("*", Capability.List)];
        Assert.True(VaultPaths.Allows(rules, "kv/team", Capability.Read));
        Assert.False(VaultPaths.Allows(rules, "kv/team/item", Capability.Read));
        Assert.True(VaultPaths.Allows(rules, "kv/another/path", Capability.List));
        Assert.False(VaultPaths.Allows(rules, "kv/team", Capability.Delete));
        Assert.False(VaultPaths.Allows([], "kv/team", Capability.List));
    }
}
