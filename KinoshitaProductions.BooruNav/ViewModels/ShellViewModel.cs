using System.Threading.Tasks;

namespace KinoshitaProductions.BooruNav.ViewModels;

public sealed class ShellViewModel(MainViewModel main) : ViewModelBase
{
    public MainViewModel Current { get; } = main;

    public Task InitializeAsync() => Current.InitializeBoorusAsync();
}
