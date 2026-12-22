using System.IO;
using DiskChecker.Application.Services;
using Xunit;

namespace DiskChecker.Tests;

public sealed class LinuxSudoHomeTests
{
    private const string Passwd =
        "root:x:0:0:root:/root:/bin/bash\n" +
        "alice:x:1000:1000:Alice:/home/alice:/bin/bash\n" +
        "bob:x:1001:1001:Bob:/srv/bob:/usr/sbin/nologin\n";

    [Fact]
    public void ResolveSudoHome_ReadsMatchingPasswdEntry()
    {
        Assert.Equal("/home/alice", SudoHomeResolver.Resolve("alice", Passwd));
        Assert.Equal("/srv/bob", SudoHomeResolver.Resolve("bob", Passwd));
    }

    [Fact]
    public void ResolveSudoHome_FallsBackToConventionalHomeForValidMissingUser()
    {
        Assert.Equal("/home/charlie", SudoHomeResolver.Resolve("charlie", Passwd));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("root")]
    [InlineData("alice; touch /tmp/pwned")]
    [InlineData("$(id)")]
    [InlineData("`id`")]
    [InlineData("alice bob")]
    [InlineData("../root")]
    [InlineData("-alice")]
    [InlineData("alice\nroot")]
    public void ResolveSudoHome_RejectsInvalidOrDangerousUserNames(string? sudoUser)
    {
        Assert.Null(SudoHomeResolver.Resolve(sudoUser, Passwd));
    }

    [Fact]
    public void ResolveSudoHome_RejectsMalformedHomeDirectoryInPasswd()
    {
        const string malformed = "eve:x:1002:1002:Evil:/home/../root:/bin/bash\n";

        Assert.Null(SudoHomeResolver.Resolve("eve", malformed));
    }
}
