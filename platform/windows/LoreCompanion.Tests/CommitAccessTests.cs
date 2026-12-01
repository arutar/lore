namespace LoreCompanion.Tests;

/// <summary>The Commit window's check of what the selected account may do, read from the output of
/// <c>lore --json auth info --with-claims</c> (the lines are as Lore printed them on the stand).</summary>
[TestClass]
public sealed class CommitAccessTests
{
    private const string Token = """{"tagName":"authUserToken","data":{"id":"7cd7","name":"Lore Administrator","token":"","preferredUsername":"admin","flagServiceAccount":false,"expires":1796122360000,"refreshExpires":0,"refreshable":true,"sessionValid":true}}""";
    private const string Done = """{"tagName":"complete","data":{"status":0,"error":{"errorCode":0,"message":"","traceLocations":[]}}}""";

    // The claims are a JSON object inside a JSON string, so their quotes come escaped.
    private static string Identity(params string[] granted)
    {
        var permissions = string.Join(",", granted.Select(name => $"\\\"{name}\\\""));
        return
        """{"tagName":"authIdentity","data":{"authUrl":"oidc+http://mega-claude:8080/auth/realms/lore","resource":"b0525a80","userId":"7cd7","claims":"{\"lore_access\":[{\"permission\":[""" + permissions + """],\"resource_id\":\"lore-b0525a80\"}],\"preferred_username\":\"admin\"}"}}""";
    }

    [TestMethod]
    public void AWriterCanCommit()
    {
        var check = CommitAccess.Parse([Token, Identity("read", "write", "owner"), Done]);
        Assert.AreEqual(AccessState.Write, check.State);
        Assert.AreEqual("admin", check.User);
    }

    [TestMethod]
    public void AReaderCanOnlyRead()
    {
        var check = CommitAccess.Parse([Token, Identity("read"), Done]);
        Assert.AreEqual(AccessState.ReadOnly, check.State);
        Assert.AreEqual("admin", check.User);
    }

    [TestMethod]
    public void NoSavedSignInAsksToSignIn()
    {
        // As Lore answered with an empty token store: the working copy's identity, then code 16.
        var check = CommitAccess.Parse([
            """{"tagName":"authUserInfo","data":{"id":"7cd7","name":"7cd7"}}""",
            """{"tagName":"complete","data":{"status":16,"error":{"errorCode":16,"message":"Not authenticated","traceLocations":[]}}}""",
        ]);
        Assert.AreEqual(AccessState.SignIn, check.State);
        Assert.IsFalse(check.Expired);
    }

    [TestMethod]
    public void AnExpiredSignInAsksToSignInAgain()
    {
        var check = CommitAccess.Parse([
            Token.Replace("\"sessionValid\":true", "\"sessionValid\":false"),
            """{"tagName":"complete","data":{"status":16,"error":{"errorCode":16,"message":"Not authenticated","traceLocations":[]}}}""",
        ]);
        Assert.AreEqual(AccessState.SignIn, check.State);
        Assert.IsTrue(check.Expired);
    }

    [TestMethod]
    public void AnUnreachableServerLeavesTheCommitToDecide()
    {
        var check = CommitAccess.Parse([
            Token,
            "not json",
            """{"tagName":"complete","data":{"status":-1,"error":{"errorCode":-1,"message":"Failed to connect to lora.local:41337","traceLocations":[]}}}""",
        ]);
        Assert.AreEqual(AccessState.Unknown, check.State);
        StringAssert.Contains(check.Detail, "Failed to connect");
    }

    [TestMethod]
    public void ARunningCommitLocksItsServerUntilItEnds()
    {
        var server = "test-" + Guid.NewGuid().ToString("N") + ".local";
        Assert.IsFalse(AccountActivity.IsCommitRunning(server));
        using (AccountActivity.CommitRunning(server))
        {
            Assert.IsTrue(AccountActivity.IsCommitRunning(server));
            Assert.IsTrue(AccountActivity.IsCommitRunning(server.ToUpperInvariant()));
            Assert.IsFalse(AccountActivity.IsCommitRunning("other-" + server));
        }
        Assert.IsFalse(AccountActivity.IsCommitRunning(server));
    }

    [TestMethod]
    public void AMarkerLeftByAnEndedProcessDoesNotLock()
    {
        var server = "test-" + Guid.NewGuid().ToString("N") + ".local";
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Lore", "busy");
        Directory.CreateDirectory(folder);
        // Process IDs are multiples of four on Windows; this one is never handed out.
        var stale = Path.Combine(folder, $"{int.MaxValue}-{Guid.NewGuid():N}");
        File.WriteAllText(stale, server);
        Assert.IsFalse(AccountActivity.IsCommitRunning(server));
        Assert.IsFalse(File.Exists(stale));
    }
}
