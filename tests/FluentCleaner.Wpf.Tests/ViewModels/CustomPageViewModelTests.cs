using FluentCleaner.Wpf.Tests.TestDoubles;
using FluentCleaner.ViewModels;
using FluentCleaner.Views;
using FluentAssertions;
using Xunit;

namespace FluentCleaner.Wpf.Tests.ViewModels;

// CustomPageViewModel tests. The VM depends on IDialogService for
// the delete confirmation dialog — that gets a stub. DeleteAsync itself
// is a private RelayCommand-generated method, so we exercise the
// surface we can reach: BuildActions (Module 8) and OpenCustomFolderCommand
// (Module 7). The actual delete flow is covered by manual smoke tests
// for now; Module 2's IDialogService stub is used wherever we can.
public class CustomPageViewModelTests
{
    private static CustomPageViewModel CreateVm(StubDialogService? dialog = null)
        => new(dialog ?? new StubDialogService());

    [Fact]
    public void BuildActions_emits_new_open_folder_share_links()
    {
        var vm = CreateVm();
        var actions = new List<PageAction>();
        vm.BuildActions(actions);

        actions.Should().NotBeEmpty();
        actions.Should().Contain(a => a.Label.Contains("CustomMenuNew"));
        actions.Should().Contain(a => a.Label.Contains("CustomMenuOpenFolder"));
        actions.Should().Contain(a => a.Label.Contains("CustomMenuReddit"));
        actions.Should().Contain(a => a.Label.Contains("CustomMenuShare"));
    }

    [Fact]
    public void BuildActions_emits_separators_between_groups()
    {
        var vm = CreateVm();
        var actions = new List<PageAction>();
        vm.BuildActions(actions);

        // The action list groups (New+OpenFolder) | (Reddit+Neowin+Deskmodder)
        // | (Share) — separators between groups. We just confirm at
        // least one separator exists.
        actions.Should().Contain(a => a.Label == "---");
    }

    [Fact]
    public void OpenCustomFolderCommand_is_registered_and_invocable()
    {
        var vm = CreateVm();
        // CanExecute is independent of the command body, so we don't
        // actually launch Explorer here.
        vm.OpenCustomFolderCommand.CanExecute(null).Should().BeTrue();
    }
}
