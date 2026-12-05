using System.Text.Json;
using DWIS.Blackboard.Configuration.Security;
using DWIS.RealTime.Core.Adapters;

namespace DWIS.RealTime.Core.Tests;

/// <summary>
/// T-SEC-3 in the process (decision D-82, M6.4): the identity a session was activated with travels as the caller of its
/// manifest calls, a refusal of the service is answered as <c>BadUserAccessDenied</c>, and a client's write is checked
/// against the providers file without any round trip.
/// </summary>
public sealed class AuthorisationTests
{
    private readonly TestDoubleAdapter _double = new();
    private readonly FakeSemanticService _semantic = new();

    private static readonly string Rig = JsonSerializer.Serialize(new
    {
        ManifestName = "Rig signals",
        Provider = new { Name = "Acme", Company = "Acme Ltd" },
        InjectionInformation = new { InjectedNodesNamespaceAlias = "nodes", ProvidedVariablesNamespaceAlias = "pv" },
        ProvidedVariables = new[] { new { VariableID = "SPP", DataType = "double", Rank = 0, InitialValue = "0" } },
        InjectedNodes = Array.Empty<object>(),
        InjectedReferences = Array.Empty<object>(),
    });

    private static readonly ProviderBindings Bindings = ProviderBindings.Parse("""{ "providers": [ { "name": "Acme", "identities": [ "alice", "CN-rig-client" ] } ] }""");

    private RealTimeCore NewCore(string profile, ProviderBindings? bindings = null) =>
        new(_double, _double, _double, _semantic, new RealTimeOptions { Profile = profile, RetrySeconds = 1 }, bindings: bindings);

    [Fact]
    public async Task The_identity_of_the_session_travels_as_the_caller_of_inject_update_and_delete()
    {
        await using var core = NewCore(SecurityProfiles.ProductionName, Bindings);
        await core.StartAsync(TestContext.Current.CancellationToken);
        var alice = new SessionId("s-alice");
        core.SessionOpened(alice);
        core.SessionActivated(alice, "alice");
        var nobody = new SessionId("s-never-activated");
        core.SessionOpened(nobody);

        _double.Call(DDHubMethods.Inject, alice, Rig).Status.Should().Be(MethodStatus.Good);
        _semantic.Callers["Acme/rig-signals"].Should().Be("alice", "the prepare carries the caller (D-82)");
        _double.Call(DDHubMethods.Update, alice, Rig).Status.Should().Be(MethodStatus.Good);
        _double.Call(DDHubMethods.Delete, alice, Rig).Status.Should().Be(MethodStatus.Good);
        _semantic.Callers["Acme/rig-signals"].Should().Be("alice", "the remove carries the caller too");

        _double.Call(DDHubMethods.Inject, nobody, Rig).Status.Should().Be(MethodStatus.Good, "the fake service refuses nobody here");
        _semantic.Callers["Acme/rig-signals"].Should().BeEmpty("a session the stack never activated has no identity");
        core.CallerOf(alice).Should().Be("alice");
        core.SessionClosed(alice);
        core.CallerOf(alice).Should().BeEmpty("the identity goes with the session");
    }

    [Fact]
    public async Task A_refusal_of_the_service_is_answered_as_BadUserAccessDenied_on_inject_and_delete()
    {
        await using var core = NewCore(SecurityProfiles.ProductionName, Bindings);
        await core.StartAsync(TestContext.Current.CancellationToken);
        var alice = new SessionId("s-alice");
        var bob = new SessionId("s-bob");
        core.SessionActivated(alice, "alice");
        core.SessionActivated(bob, "bob");
        _semantic.RefusedCallers.Add("bob");

        _double.Call(DDHubMethods.Inject, alice, Rig).Status.Should().Be(MethodStatus.Good);
        _double.Call(DDHubMethods.Inject, bob, Rig).Status.Should().Be(MethodStatus.BadUserAccessDenied, "the service's PermissionDenied is the client's BadUserAccessDenied");
        _double.Call(DDHubMethods.Delete, bob, Rig).Status.Should().Be(MethodStatus.BadUserAccessDenied);
        _double.Variables.Keys.Should().Contain(("Acme", "SPP"), "bob's refused delete touched nothing");
        _double.Call(DDHubMethods.Delete, alice, Rig).Status.Should().Be(MethodStatus.Good);
    }

    [Fact]
    public async Task In_production_a_session_may_write_only_the_providers_the_file_binds_to_its_identity()
    {
        await using var core = NewCore(SecurityProfiles.ProductionName, Bindings);
        var alice = new SessionId("s-alice");
        var bob = new SessionId("s-bob");
        var certificate = new SessionId("s-cert");
        var unknown = new SessionId("s-unknown");
        core.SessionActivated(alice, "alice");
        core.SessionActivated(bob, "bob");
        core.SessionActivated(certificate, "CN-rig-client");

        core.MayWrite("Acme", alice).Should().BeTrue();
        core.MayWrite("Acme", certificate).Should().BeTrue("a certificate's common name is an identity too");
        core.MayWrite("Acme", bob).Should().BeFalse("bob is not bound to Acme");
        core.MayWrite("Other", alice).Should().BeFalse("a provider not in the file may be changed by nobody");
        core.MayWrite("Acme", unknown).Should().BeFalse("a session with no identity is not bound");
        core.MayWrite("acme", alice).Should().BeFalse("provider names compare exactly");
    }

    [Fact]
    public async Task In_the_lab_every_session_may_write_everything_and_without_a_file_production_lets_nobody_write()
    {
        await using var lab = NewCore(SecurityProfiles.LabName);
        var anonymous = new SessionId("s-anon");
        lab.SessionActivated(anonymous, "anonymous");
        lab.MayWrite("Acme", anonymous).Should().BeTrue();
        lab.MayWrite("Other", new SessionId("s-unknown")).Should().BeTrue();

        await using var production = NewCore(SecurityProfiles.ProductionName);
        production.Bindings.Should().BeSameAs(ProviderBindings.Empty);
        var alice = new SessionId("s-alice");
        production.SessionActivated(alice, "alice");
        production.MayWrite("Acme", alice).Should().BeFalse("no file, no binding");
    }

    [Fact]
    public async Task A_peers_manifest_from_the_hub_and_the_rebuild_carry_no_caller()
    {
        await using var core = NewCore(SecurityProfiles.ProductionName, Bindings);
        await core.StartAsync(TestContext.Current.CancellationToken);

        var outcome = await core.Injector.InjectAsync(Rig, "hub:rig-7:peer", TestContext.Current.CancellationToken);

        outcome.Status.Should().Be(MethodStatus.Good);
        _semantic.Callers["Acme/rig-signals"].Should().BeEmpty("the origin says it is a peer's; the service decides on that (M6.5)");
    }
}
