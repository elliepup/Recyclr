using System.IO;
using Recyclr.Services;
using Recyclr.ViewModels;

namespace Recyclr.Tests;

public sealed class SettingsTests : IDisposable
{
    private const string Guid1 = "11111111-1111-1111-1111-111111111111";
    private const string Guid2 = "22222222-2222-2222-2222-222222222222";

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "recyclr-tests", Guid.NewGuid().ToString("N"));
    private string SettingsPath => Path.Combine(_dir, "settings.json");

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private static AppConfig Files(string clientId = Guid1) => new() { ClientId = clientId, Tenant = "organizations" };

    private SettingsViewModel Vm(AppConfig? defaults = null, AppConfig? running = null)
    {
        defaults ??= Files();
        return new SettingsViewModel(UserSettings.Load(SettingsPath), defaults, running ?? defaults);
    }

    // ------------------------------------------------------------------ config layering

    [Fact]
    public void Blank_settings_leave_the_files_alone()
    {
        var config = Files().With(new UserSettings { ClientId = " ", Tenant = "" });
        Assert.Equal((Guid1, "organizations", "AllSites.FullControl"), (config.ClientId, config.Tenant, config.SharePointScopes.Single()));
    }

    [Fact]
    public void Saved_settings_override_the_files()
    {
        var config = Files().With(new UserSettings { ClientId = Guid2, Tenant = "contoso.onmicrosoft.com", SharePointScope = "AllSites.Manage" });
        Assert.Equal((Guid2, "contoso.onmicrosoft.com", "AllSites.Manage"), (config.ClientId, config.Tenant, config.SharePointScopes.Single()));
    }

    [Fact]
    public void A_damaged_settings_file_gives_defaults()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(SettingsPath, "{ nope");
        Assert.Null(UserSettings.Load(SettingsPath).ClientId);
        Assert.Equal(DetectorOptions.Default, UserSettings.Load(SettingsPath).Detector);
    }

    // ------------------------------------------------------------------ validation

    [Theory]
    [InlineData("", true)]
    [InlineData(Guid2, true)]
    [InlineData("not-a-guid", false)]
    public void Client_id_must_be_a_guid(string value, bool valid)
    {
        var vm = Vm();
        vm.ClientId = value;
        Assert.Equal(valid, vm.ClientIdError is null);
    }

    [Theory]
    [InlineData("organizations", true)]
    [InlineData("common", true)]
    [InlineData(Guid2, true)]
    [InlineData("contoso.onmicrosoft.com", true)]
    [InlineData("contoso", false)]
    [InlineData("https://contoso.sharepoint.com", false)]
    public void Tenant_must_be_an_id_a_domain_or_organizations(string value, bool valid)
    {
        var vm = Vm();
        vm.Tenant = value;
        Assert.Equal(valid, vm.TenantError is null);
    }

    [Theory]
    [InlineData("", true)]
    [InlineData("10", true)]
    [InlineData("9", false)]
    [InlineData("abc", false)]
    [InlineData("100001", false)]
    public void Minimum_items_must_be_in_range(string value, bool valid)
    {
        var vm = Vm();
        vm.MinItems = value;
        Assert.Equal(valid, vm.MinItemsError is null);
        Assert.Equal(!valid, vm.HasErrors);
    }

    [Fact]
    public void Cant_save_with_errors_or_without_changes()
    {
        var vm = Vm();
        Assert.False(vm.CanSave);

        vm.MaxGapMinutes = "0";
        Assert.True(vm.HasChanges);
        Assert.False(vm.CanSave);

        vm.MaxGapMinutes = "5";
        Assert.True(vm.CanSave);
    }

    // ------------------------------------------------------------------ saving

    [Fact]
    public void Saving_writes_the_file_and_applies_the_detector()
    {
        var vm = Vm();
        DetectorOptions? applied = null;
        vm.DetectorChanged += o => applied = o;

        vm.MinItems = "50";
        vm.LookbackDays = "30";
        vm.SaveCommand.Execute(null);

        Assert.Equal(new DetectorOptions(50, 3, 30), applied);
        Assert.Equal(new DetectorOptions(50, 3, 30), UserSettings.Load(SettingsPath).Detector);
        Assert.False(vm.HasChanges);
        Assert.Equal("Saved.", vm.Message);
    }

    [Fact]
    public void The_default_scope_isnt_stored()
    {
        var vm = Vm();
        vm.UseManageScope = true;
        vm.SaveCommand.Execute(null);
        Assert.Equal("AllSites.Manage", UserSettings.Load(SettingsPath).SharePointScope);

        vm.UseWriteScope = true;
        vm.SaveCommand.Execute(null);
        Assert.Equal("AllSites.Write", UserSettings.Load(SettingsPath).SharePointScope);

        vm.UseFullControlScope = true; // the default
        vm.SaveCommand.Execute(null);
        Assert.Null(UserSettings.Load(SettingsPath).SharePointScope);
    }

    [Fact]
    public void FullControl_is_the_default_scope()
    {
        var vm = Vm();
        Assert.Equal((true, false, false), (vm.UseFullControlScope, vm.UseManageScope, vm.UseWriteScope));
    }

    [Fact]
    public void A_saved_scope_is_shown()
    {
        var saved = UserSettings.Load(SettingsPath);
        saved.SharePointScope = "AllSites.Write";
        saved.Save();
        var vm = Vm();
        Assert.Equal((false, false, true), (vm.UseFullControlScope, vm.UseManageScope, vm.UseWriteScope));
    }

    [Fact]
    public void Saving_a_connection_change_reconnects_and_a_detector_change_doesnt()
    {
        var vm = Vm();
        int reconnects = 0;
        vm.RequestReconnect = () => reconnects++;

        vm.MinItems = "50";
        vm.SaveCommand.Execute(null);
        Assert.Equal(0, reconnects);

        vm.ClientId = Guid2;
        vm.SaveCommand.Execute(null);
        Assert.Equal(1, reconnects);
        Assert.Equal("Saved. Reconnecting…", vm.Message);
    }

    [Fact]
    public void A_connection_change_waits_while_a_restore_runs()
    {
        var vm = Vm();
        int reconnects = 0;
        vm.RequestReconnect = () => reconnects++;
        vm.CanReconnect = () => false;

        vm.ClientId = Guid2;
        vm.SaveCommand.Execute(null);

        Assert.Equal(0, reconnects);
        Assert.True(vm.NeedsReconnect);
        Assert.False(vm.ReconnectCommand.CanExecute(null));
        Assert.Contains("when the restore finishes", vm.Message);
    }

    // ------------------------------------------------------------------ setup screen

    [Fact]
    public void Connect_needs_a_valid_client_id()
    {
        var vm = Vm(defaults: Files(clientId: ""));
        Assert.False(vm.ConnectCommand.CanExecute(null));

        vm.ClientId = "nope";
        Assert.False(vm.ConnectCommand.CanExecute(null));

        vm.ClientId = Guid2;
        Assert.True(vm.ConnectCommand.CanExecute(null));
    }

    [Fact]
    public void Connect_accepts_a_client_id_from_the_config_files()
    {
        var vm = Vm(defaults: Files(clientId: Guid1));
        Assert.True(vm.ConnectCommand.CanExecute(null));
        Assert.EndsWith(Guid1, vm.BrokerRedirectUri);
    }

    [Fact]
    public void Connect_saves_then_reconnects()
    {
        var vm = Vm(defaults: Files(clientId: ""));
        bool reconnected = false;
        vm.RequestReconnect = () => reconnected = UserSettings.Load(SettingsPath).ClientId == Guid2;

        vm.ClientId = Guid2;
        vm.Tenant = "contoso.onmicrosoft.com";
        vm.ConnectCommand.Execute(null);

        Assert.True(reconnected); // the settings were on disk before the reconnect
        Assert.Equal("contoso.onmicrosoft.com", UserSettings.Load(SettingsPath).Tenant);
    }

    [Fact]
    public void The_broker_redirect_uri_fills_in_the_client_id()
    {
        var vm = Vm(defaults: Files(clientId: ""));
        Assert.Equal("ms-appx-web://microsoft.aad.brokerplugin/<client-id>", vm.BrokerRedirectUri);

        vm.ClientId = Guid2.ToUpperInvariant();
        Assert.Equal($"ms-appx-web://microsoft.aad.brokerplugin/{Guid2}", vm.BrokerRedirectUri);
    }

    [Fact]
    public void A_failed_save_says_so_and_keeps_the_old_settings()
    {
        Directory.CreateDirectory(SettingsPath); // a folder where the file should be: the write fails
        var vm = Vm();

        vm.MinItems = "50";
        vm.SaveCommand.Execute(null);

        Assert.True(vm.MessageIsError);
        Assert.StartsWith("Couldn't save", vm.Message);
        Assert.Equal(DetectorOptions.Default, vm.Detector);
        Assert.True(vm.CanSave);
    }

    [Fact]
    public void Editing_clears_the_last_message()
    {
        var vm = Vm();
        vm.MinItems = "50";
        vm.SaveCommand.Execute(null);
        vm.MinItems = "60";
        Assert.Null(vm.Message);
    }
}
