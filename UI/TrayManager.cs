using System;
using System.Collections.Generic;
using Avalonia.Controls;
using FrogHub.Models;
using FrogHub.Services;

namespace FrogHub.UI;

/// <summary>
/// Cross-platform system tray icon & context menu using Avalonia TrayIcon + NativeMenu
/// (StatusNotifierItem on Linux KDE/GNOME, Shell_NotifyIcon on Windows) + desktop notifications.
/// </summary>
public sealed class TrayManager : IDisposable
{
    private readonly TrayIcon _trayIcon;
    private readonly NativeMenuItem _startupItem;
    private readonly NativeMenu _modesSubMenu;
    private bool _disposed;

    public event Action? OpenHudRequested;
    public event Action? OpenCommandCenterRequested;
    public event Action? OpenRadialRequested;
    public event Action? CaptureRequested;
    public event Action<WorkspaceMode>? ActivateWorkspaceRequested;
    public event Action? StartLmStudioRequested;
    public event Action? OpenSettingsRequested;
    public event Action<bool>? ToggleStartupRequested;
    public event Action? OpenConfigRequested;
    public event Action? OpenLogRequested;
    public event Action? ExitRequested;

    public TrayManager(FrogConfig config)
    {
        var menu = new NativeMenu();

        var openHud = new NativeMenuItem("Ouvrir HUD F.R.O.G. (Alt+J / Ctrl+Shift+Space)");
        openHud.Click += (_, _) => OpenHudRequested?.Invoke();
        menu.Add(openHud);

        var openCmd = new NativeMenuItem("Command Center (Tab)");
        openCmd.Click += (_, _) => OpenCommandCenterRequested?.Invoke();
        menu.Add(openCmd);

        var openRadial = new NativeMenuItem("Ouvrir Roue Radiale");
        openRadial.Click += (_, _) => OpenRadialRequested?.Invoke();
        menu.Add(openRadial);

        var capture = new NativeMenuItem("Capturer une zone (Ctrl+Shift+S)");
        capture.Click += (_, _) => CaptureRequested?.Invoke();
        menu.Add(capture);

        menu.Add(new NativeMenuItemSeparator());

        _modesSubMenu = new NativeMenu();
        RebuildWorkspaces(config.Workspaces);
        var modesItem = new NativeMenuItem("Modes / Workspaces") { Menu = _modesSubMenu };
        menu.Add(modesItem);

        var lmStudio = new NativeMenuItem("Démarrer LM Studio (:1234)");
        lmStudio.Click += (_, _) => StartLmStudioRequested?.Invoke();
        menu.Add(lmStudio);

        menu.Add(new NativeMenuItemSeparator());

        var settings = new NativeMenuItem("Réglages F.R.O.G. (UI)");
        settings.Click += (_, _) => OpenSettingsRequested?.Invoke();
        menu.Add(settings);

        var startupLabel = OperatingSystem.IsWindows()
            ? "Lancer au démarrage de Windows"
            : "Lancer au démarrage de la session";
        _startupItem = new NativeMenuItem(startupLabel)
        {
            ToggleType = NativeMenuItemToggleType.CheckBox,
            IsChecked = config.StartWithWindows
        };
        _startupItem.Click += (_, _) =>
        {
            _startupItem.IsChecked = !_startupItem.IsChecked;
            ToggleStartupRequested?.Invoke(_startupItem.IsChecked);
        };
        menu.Add(_startupItem);

        var openConfig = new NativeMenuItem("Ouvrir config.json");
        openConfig.Click += (_, _) => OpenConfigRequested?.Invoke();
        menu.Add(openConfig);

        var openLog = new NativeMenuItem("Ouvrir frog.log");
        openLog.Click += (_, _) => OpenLogRequested?.Invoke();
        menu.Add(openLog);

        menu.Add(new NativeMenuItemSeparator());

        var exit = new NativeMenuItem("Quitter F.R.O.G.");
        exit.Click += (_, _) => ExitRequested?.Invoke();
        menu.Add(exit);

        _trayIcon = new TrayIcon
        {
            Icon = FrogIconFactory.CreateTrayWindowIcon(64),
            ToolTipText = "F.R.O.G. — Hub & Assistant",
            Menu = menu,
            IsVisible = true
        };
        _trayIcon.Clicked += (_, _) => OpenHudRequested?.Invoke();
    }

    public void RebuildWorkspaces(IReadOnlyList<WorkspaceMode> workspaces)
    {
        _modesSubMenu.Items.Clear();
        foreach (var ws in workspaces)
        {
            var captured = ws;
            var item = new NativeMenuItem($"{ws.Name} — {ws.Subtitle}");
            item.Click += (_, _) => ActivateWorkspaceRequested?.Invoke(captured);
            _modesSubMenu.Add(item);
        }
    }

    public void SetStartupChecked(bool isChecked)
    {
        if (_startupItem.IsChecked != isChecked)
        {
            _startupItem.IsChecked = isChecked;
        }
    }

    public void ShowBalloon(string title, string text)
    {
        if (_disposed)
        {
            return;
        }

        try
        {
            if (OperatingSystem.IsLinux())
            {
                var notifySend = PlatformProcess.FindExecutable("notify-send");
                if (!string.IsNullOrWhiteSpace(notifySend))
                {
                    _ = PlatformProcess.RunCommandAsync(notifySend, ["-a", "F.R.O.G.", title, text], timeoutMs: 3000);
                }
            }
        }
        catch (Exception ex)
        {
            Logger.Error("ShowBalloon failed", ex);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _trayIcon.IsVisible = false;
        _trayIcon.Dispose();
    }
}
