using System.Text.Json.Nodes;
using GhostShow.App.Client;
using GhostShow.App.ViewModels;
using GhostShow.Core.Storage;
using Xunit;

namespace GhostShow.App.Tests;

/// <summary>
/// A page built from other sources than the show computer (its /app/ not rebuilt after a change) says so among the
/// warnings, for as long as it's open; one built from the same sources, and the show computer's own window, don't
/// (docs/plan-remote.md, step 3).
/// </summary>
public sealed class PageBuildTests
{
    static void Until(Func<bool> condition, string what)
    {
        var until = DateTime.UtcNow.AddSeconds(10);
        while (!condition())
        {
            if (DateTime.UtcNow > until) throw new TimeoutException($"Timed out waiting until {what}.");
            WindowRig.Pump(20);
        }
    }

    /// <summary>A device's model, as a browser page has it, built from <paramref name="builtFrom"/>; once its show and a few statuses have arrived.</summary>
    sealed class Device : IDisposable
    {
        readonly CancellationTokenSource _stop = new();

        public Device(WindowRig rig, string? builtFrom)
        {
            Model = new ConnectedShellViewModel(new RemoteShow(WindowConnection.To(rig.Server.Remote), FixtureProfileLoader.LoadBuiltIn()) { BuiltFrom = builtFrom });
            Model.Connection.Arrived += hello =>
            {
                Hellos++;
                ShowComputerSources = hello["appSources"]?.GetValue<string>();
            };
            Model.Connection.StatusArrived += _ => Statuses += Hellos > 0 ? 1 : 0;
            _ = Model.Connection.RunAsync(_stop.Token);
            WaitForStatuses();
        }

        public ConnectedShellViewModel Model { get; }
        public int Hellos { get; private set; }
        public int Statuses { get; private set; }
        public string? ShowComputerSources { get; private set; }

        /// <summary>A few statuses more: each sets the show computer's warnings again.</summary>
        public void WaitForStatuses()
        {
            int after = Statuses + 3;
            Until(() => Statuses >= after, "a few statuses arrived");
        }

        public void Dispose()
        {
            _stop.Cancel();
            WindowRig.Pump(100);
        }
    }

    [Fact]
    public Task A_page_built_from_other_sources_warns_and_one_built_from_the_same_doesn_t() => Ui.Run(() =>
    {
        using var rig = new WindowRig();

        // The show computer's window is the same program: it doesn't check.
        string showComputer;
        using (var window = new Device(rig, builtFrom: null))
        {
            showComputer = window.ShowComputerSources!;
            Assert.Matches("^[0-9a-f]{16}$", showComputer);
            Assert.DoesNotContain(ConnectedShellViewModel.BuiltApartWarning, window.Model.Warnings);
        }
        Assert.DoesNotContain(ConnectedShellViewModel.BuiltApartWarning, rig.ViewModel.Warnings);

        using (var current = new Device(rig, builtFrom: showComputer))
        {
            Assert.DoesNotContain(ConnectedShellViewModel.BuiltApartWarning, current.Model.Warnings);
        }

        using var stale = new Device(rig, builtFrom: "0123456789abcdef");
        Assert.Equal(1, stale.Model.Warnings.Count(w => w == ConnectedShellViewModel.BuiltApartWarning));

        // It stays: through the statuses, and when the whole show arrives again (another show opened, say).
        stale.WaitForStatuses();
        stale.Model.Connection.Link.Resync();
        Until(() => stale.Hellos == 2, "the show arrived again");
        stale.WaitForStatuses();
        Assert.Equal(1, stale.Model.Warnings.Count(w => w == ConnectedShellViewModel.BuiltApartWarning));
    });
}
