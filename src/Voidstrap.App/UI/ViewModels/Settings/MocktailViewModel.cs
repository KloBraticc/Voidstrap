using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using Voidstrap.Platform.Linux;
using Voidstrap.Resources;
using Voidstrap.Utility;

namespace Voidstrap.UI.ViewModels.Settings;

public sealed class MocktailViewModel : NotifyPropertyChangedViewModel
{
	private string _configPath = string.Empty;
	private string _configText = string.Empty;
	private string _runtimeStatus = string.Empty;

	public MocktailViewModel()
	{
		SaveCommand = new AsyncRelayCommand(SaveAsync);
		ReloadCommand = new AsyncRelayCommand(LoadAsync);
		OpenFolderCommand = new AsyncRelayCommand(OpenFolderAsync);
		BrowseExecutableCommand = new RelayCommand(BrowseExecutable);
		_ = LoadAsync();
	}

	public ICommand SaveCommand { get; }
	public ICommand ReloadCommand { get; }
	public ICommand OpenFolderCommand { get; }
	public ICommand BrowseExecutableCommand { get; }

	public string ConfigPath
	{
		get => _configPath;
		private set => SetProperty(ref _configPath, value);
	}

	public string ConfigText
	{
		get => _configText;
		set => SetProperty(ref _configText, value);
	}

	public string RuntimeStatus
	{
		get => _runtimeStatus;
		private set => SetProperty(ref _runtimeStatus, value);
	}

	public string ExecutablePath
	{
		get => App.Settings.Prop.MocktailExecutablePath;
		set
		{
			string path = value?.Trim() ?? string.Empty;
			if (App.Settings.Prop.MocktailExecutablePath == path)
				return;
			App.Settings.Prop.MocktailExecutablePath = path;
			App.Settings.Save();
			UpdateProviderPath();
			OnPropertyChanged(nameof(ExecutablePath));
			_ = LoadAsync();
		}
	}

	private async Task LoadAsync()
	{
		try
		{
			MocktailConfiguration.ConfigLocation location = await MocktailConfiguration.ResolveAsync().ConfigureAwait(true);
			ConfigPath = location.YamlPath;
			RuntimeStatus = location.Provider;
			ConfigText = File.Exists(location.YamlPath)
				? await File.ReadAllTextAsync(location.YamlPath).ConfigureAwait(true)
				: MocktailConfiguration.ReadExampleConfiguration();
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or PlatformNotSupportedException)
		{
			App.Logger?.WriteLine("MocktailViewModel::Load", ex.Message);
			ConfigPath = LinuxMocktailRuntimeProvider.MocktailConfigRoot(false) + Path.DirectorySeparatorChar + "config.yaml";
			RuntimeStatus = Strings.Menu_Mocktail_Title;
			ConfigText = File.Exists(ConfigPath)
				? await File.ReadAllTextAsync(ConfigPath).ConfigureAwait(true)
				: MocktailConfiguration.ReadExampleConfiguration();
		}
		OnPropertyChanged(nameof(ExecutablePath));
	}

	private async Task SaveAsync()
	{
		try
		{
			await MocktailConfiguration.SaveConfigurationAsync(ConfigPath, ConfigText).ConfigureAwait(true);
			App.Logger?.WriteLine("MocktailViewModel::Save", "Saved Mocktail's configuration");
			Frontend.ShowMessageBox(Strings.Ui_Main_ChangesSaved, System.Windows.MessageBoxImage.Information, System.Windows.MessageBoxButton.OK);
		}
		catch (Exception ex)
		{
			App.Logger?.WriteException("MocktailViewModel::Save", ex);
		}
	}

	private async Task OpenFolderAsync()
	{
		try
		{
			string folder = Path.GetDirectoryName(ConfigPath)!;
			Directory.CreateDirectory(folder);
			PlatformShell.TryOpenUrl(folder);
		}
		catch (Exception ex)
		{
			App.Logger?.WriteException("MocktailViewModel::OpenFolder", ex);
		}
		await Task.CompletedTask;
	}

	private void BrowseExecutable()
	{
		OpenFileDialog dialog = new() { CheckFileExists = true, Multiselect = false };
		if (dialog.ShowDialog() == true)
			ExecutablePath = dialog.FileName;
	}

	private static void UpdateProviderPath()
	{
		if (Voidstrap.Utility.Platform.RuntimeHost is LinuxPlatformHost host)
			host.SelectPlayerRuntime(LinuxRuntimeChoice.PlayerRuntime, App.Settings.Prop.MocktailExecutablePath);
	}
}
