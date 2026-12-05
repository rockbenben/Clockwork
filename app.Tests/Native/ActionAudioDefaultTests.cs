using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using Clockwork.Native;
using NAudio.CoreAudioApi;

namespace Clockwork.Tests.Native;

public class ActionAudioDefaultTests
{
    internal sealed class Endpoint(List<string>? calls = null) : IActionAudioEndpoint
    {
        internal string Value = "canonical-id", Status = "Active";
        internal Action? OnState;
        internal int Disposals;
        public string Id => Value;
        public string State { get { OnState?.Invoke(); return Status; } }
        public string Name => "Owned endpoint";
        public string Icon => "";
        public bool Mute { get => throw new Exception("volume activation"); set => throw new Exception("volume activation"); }
        public double Volume { get => throw new Exception("volume activation"); set => throw new Exception("volume activation"); }
        public double Peak => throw new Exception("meter activation");
        public void Dispose() { Disposals++; calls?.Add("device-dispose"); }
    }
    internal sealed class Policy(List<string>? calls = null) : IActionAudioDefaultPolicy
    {
        internal string? Id;
        internal Role Role;
        internal int Writes, Disposals;
        internal Action? OnSet;
        internal Exception? Failure;
        public void SetDefault(string id, Role role) { Writes++; Id = id; Role = role; calls?.Add("set"); OnSet?.Invoke(); if (Failure != null) throw Failure; }
        public void Dispose() { Disposals++; calls?.Add("policy-dispose"); }
    }
    [Theory] [InlineData("output-id")] [InlineData("input-id")]
    public void Default_setting_uses_the_selected_active_endpoint_and_the_existing_multimedia_role(string id)
    {
        var calls = new List<string>(); var device = new Endpoint(calls); var policy = new Policy(calls);
        ActionAudioDefault.Apply(" " + id + " ", value => { Assert.Equal(id, value); calls.Add("open"); return device; }, () => { calls.Add("create"); return policy; }, () => { });
        Assert.Equal("canonical-id", policy.Id); Assert.Equal(Role.Multimedia, policy.Role); Assert.Equal(1, policy.Writes);
        Assert.Equal(new[] { "open", "create", "set", "policy-dispose", "device-dispose" }, calls);
    }
    [Theory] [InlineData("Disabled")] [InlineData("Unplugged")] [InlineData("NotPresent")] [InlineData("Active, Disabled")] [InlineData("active")]
    public void A_nonactive_device_fails_before_creating_the_policy(string state)
    {
        var device = new Endpoint { Status = state }; int created = 0;
        Assert.Throws<InvalidOperationException>(() => ActionAudioDefault.Apply("id", _ => device, () => { created++; return new Policy(); }, () => { }));
        Assert.Equal(0, created); Assert.Equal(1, device.Disposals);
    }
    [Theory] [InlineData("")] [InlineData(" ")] [InlineData("bad\0id")] [InlineData("bad\nid")] [InlineData("bad\rid")]
    public void Invalid_ids_never_open_hardware_or_policy(string id)
    {
        bool opened = false;
        Assert.Throws<InvalidDataException>(() => ActionAudioDefault.Apply(id, _ => { opened = true; return new Endpoint(); }, () => new Policy(), () => { })); Assert.False(opened);
    }
    [Fact]
    public void A_long_or_invalid_canonical_id_is_rejected_and_releases_the_open_endpoint()
    {
        bool opened = false; Assert.Throws<InvalidDataException>(() => ActionAudioDefault.Apply(new string('x', 4097), _ => { opened = true; return new Endpoint(); }, () => new Policy(), () => { })); Assert.False(opened);
        var device = new Endpoint { Value = "" }; int policies = 0;
        Assert.Throws<InvalidDataException>(() => ActionAudioDefault.Apply("id", _ => device, () => { policies++; return new Policy(); }, () => { })); Assert.Equal(0, policies); Assert.Equal(1, device.Disposals);
    }
    [Theory] [InlineData("before-open")] [InlineData("after-open")] [InlineData("after-state")] [InlineData("after-create")] [InlineData("after-set")]
    public void Cancellation_observes_each_admission_boundary_and_releases_every_acquired_object(string point)
    {
        bool stop = point == "before-open"; int opens = 0, creates = 0; var device = new Endpoint(); var policy = new Policy();
        device.OnState = () => { if (point == "after-state") stop = true; }; policy.OnSet = () => { if (point == "after-set") stop = true; };
        Assert.Throws<OperationCanceledException>(() => ActionAudioDefault.Apply("id", _ => { opens++; if (point == "after-open") stop = true; return device; },
            () => { creates++; if (point == "after-create") stop = true; return policy; }, () => { if (stop) throw new OperationCanceledException(); }));
        Assert.Equal(point == "after-set" ? 1 : 0, policy.Writes); Assert.Equal(opens, device.Disposals); Assert.Equal(creates, policy.Disposals);
    }
    [Fact]
    public void A_failed_native_set_preserves_its_cause_and_disposes_policy_before_device()
    {
        var calls = new List<string>(); var cause = new UnauthorizedAccessException("owned denial"); var device = new Endpoint(calls); var policy = new Policy(calls) { Failure = cause };
        Assert.Same(cause, Assert.Throws<UnauthorizedAccessException>(() => ActionAudioDefault.Apply("id", _ => device, () => policy, () => { })));
        Assert.Equal(new[] { "set", "policy-dispose", "device-dispose" }, calls);
    }
    [Theory] [InlineData(0)] [InlineData(1)]
    public void Successful_hresult_values_accept_exact_id_and_role_and_release_once(int result)
    {
        object instance = new(); int released = 0, calls = 0;
        var policy = ActionAudioDefaultPolicy.Open(() => instance, actual => { Assert.Same(instance, actual); return (id, role) => { calls++; Assert.Equal("id", id); Assert.Equal(Role.Multimedia, role); return result; }; }, actual => { Assert.Same(instance, actual); released++; });
        policy.SetDefault("id", Role.Multimedia); policy.Dispose(); policy.Dispose(); Assert.Throws<ObjectDisposedException>(() => policy.SetDefault("id", Role.Multimedia)); Assert.Equal(1, calls); Assert.Equal(1, released);
    }
    [Theory] [InlineData(unchecked((int)0x80070005))] [InlineData(unchecked((int)0x80004005))]
    public void Failed_hresult_is_not_swallowed_or_reported_as_success(int result)
    {
        int released = 0; using (var policy = ActionAudioDefaultPolicy.Open(() => new(), _ => (_, _) => result, _ => released++))
        { var error = Assert.ThrowsAny<Exception>(() => policy.SetDefault("id", Role.Multimedia)); Assert.Equal(result, error.HResult); }
        Assert.Equal(1, released);
    }
    [Theory] [InlineData(unchecked((int)0x80040154))] [InlineData(unchecked((int)0x80004002))]
    public void Missing_native_class_or_interface_has_the_localized_unavailable_error(int code)
    {
        int released = 0; var cause = new COMException("owned COM failure", code);
        var error = Assert.Throws<NotSupportedException>(() => ActionAudioDefaultPolicy.Open(() => throw cause, _ => (_, _) => 0, _ => released++));
        Assert.Same(cause, error.InnerException); Assert.Equal(0, released);
    }
    [Fact]
    public void Failed_interface_binding_releases_the_created_object_and_preserves_the_cause()
    {
        object instance = new(); int released = 0; var cause = new InvalidCastException("owned binding failure");
        var error = Assert.Throws<NotSupportedException>(() => ActionAudioDefaultPolicy.Open(() => instance, _ => throw cause, actual => { Assert.Same(instance, actual); released++; }));
        Assert.Same(cause, error.InnerException); Assert.Equal(1, released);
    }
    [Fact]
    public void Unexpected_activation_or_binding_failures_keep_their_original_error()
    {
        var cause = new UnauthorizedAccessException("owned factory denial"); int releases = 0;
        Assert.Same(cause, Assert.Throws<UnauthorizedAccessException>(() => ActionAudioDefaultPolicy.Open(() => throw cause, _ => (_, _) => 0, _ => releases++)));
        Assert.Same(cause, Assert.Throws<UnauthorizedAccessException>(() => ActionAudioDefaultPolicy.Open(() => new(), _ => throw cause, _ => releases++))); Assert.Equal(1, releases);
    }
    [Fact]
    public void Production_activation_is_guarded_from_the_test_host()
        => Assert.Throws<InvalidOperationException>(() => ActionAudioDefaultPolicy.Create());
    [Fact]
    public void Native_slot_and_marshalling_match_the_pinned_independent_binding_contract()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory); while (directory != null && !File.Exists(Path.Combine(directory.FullName, "app.Tests/Fixtures/EarTrumpetPolicyConfigContract.json"))) directory = directory.Parent;
        Assert.NotNull(directory); using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory.FullName, "app.Tests/Fixtures/EarTrumpetPolicyConfigContract.json"))); var contract = json.RootElement;
        var type = typeof(IAudioDefaultPolicyConfig); Assert.True(type.IsImport); Assert.Equal(contract.GetProperty("interfaceId").GetGuid(), type.GUID);
        Assert.Equal(contract.GetProperty("classId").GetGuid(), (Guid)typeof(ActionAudioDefaultPolicy).GetField("ClassId", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!);
        var methods = type.GetMethods().OrderBy(method => method.MetadataToken).ToArray(); int slot = contract.GetProperty("setDefaultSlotAfterIUnknown").GetInt32();
        Assert.Equal("SetDefaultEndpoint", methods[slot].Name); Assert.Equal(typeof(int), methods[slot].ReturnType); Assert.True(methods[slot].GetMethodImplementationFlags().HasFlag(MethodImplAttributes.PreserveSig));
        Assert.Equal(UnmanagedType.LPWStr, methods[slot].GetParameters()[0].GetCustomAttribute<MarshalAsAttribute>()!.Value); Assert.Equal(typeof(Role), methods[slot].GetParameters()[1].ParameterType);
        Assert.Equal(typeof(int), Enum.GetUnderlyingType(typeof(Role)));
        int actualRole = (int)Role.Multimedia; Assert.Equal(contract.GetProperty("multimediaRole").GetInt32(), actualRole);
        using var license = typeof(ActionAudioDefaultPolicy).Assembly.GetManifestResourceStream("Clockwork.EarTrumpet.License.txt"); Assert.NotNull(license); string notice = new StreamReader(license).ReadToEnd();
        Assert.Contains("The MIT License", notice); Assert.Contains("Copyright (c) 2015", notice); Assert.DoesNotContain("Excluded Entities", notice);
    }
}
