using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;
using FrogHub.Models;
using FrogHub.Services;

namespace FrogHub.UI;

public sealed class TrayManager : IDisposable
{
    private readonly NotifyIcon _notifyIcon;
    private readonly Icon _trayIcon;
    private readonly ToolStripMenuItem _startupItem;
    private readonly ToolStripMenuItem _modesMenu;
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
        _trayIcon = FrogIconFactory.CreateTrayIcon(32);

        var menu = new ContextMenuStrip();
        menu.Items.Add("Ouvrir HUD F.R.O.G. (Alt+J / Ctrl+Shift+Space)", null, (_, _) => OpenHudRequested?.Invoke());
        menu.Items.Add("Command Center (Tab)", null, (_, _) => OpenCommandCenterRequested?.Invoke());
        menu.Items.Add("Ouvrir Roue Radiale", null, (_, _) => OpenRadialRequested?.Invoke());
        menu.Items.Add("Capturer une zone (Ctrl+Shift+S)", null, (_, _) => CaptureRequested?.Invoke());
        menu.Items.Add(new ToolStripSeparator());

        _modesMenu = new ToolStripMenuItem("Modes / Workspaces");
        RebuildWorkspaces(config.Workspaces);
        menu.Items.Add(_modesMenu);
        menu.Items.Add("Démarrer LM Studio (:1234)", null, (_, _) => StartLmStudioRequested?.Invoke());
        menu.Items.Add(new ToolStripSeparator());

        menu.Items.Add("Réglages F.R.O.G. (UI)", null, (_, _) => OpenSettingsRequested?.Invoke());
        _startupItem = new ToolStripMenuItem("Lancer au démarrage de Windows")
        {
            Checked = config.StartWithWindows,
            CheckOnClick = true
        };
        _startupItem.CheckedChanged += (_, _) => ToggleStartupRequested?.Invoke(_startupItem.Checked);
        menu.Items.Add(_startupItem);
        menu.Items.Add("Ouvrir config.json", null, (_, _) => OpenConfigRequested?.Invoke());
        menu.Items.Add("Ouvrir frog.log", null, (_, _) => OpenLogRequested?.Invoke());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Quitter F.R.O.G.", null, (_, _) => ExitRequested?.Invoke());

        _notifyIcon = new NotifyIcon
        {
            Icon = _trayIcon,
            Text = "F.R.O.G. — Hub & Assistant (Clic: HUD | Clic molette: Roue)",
            ContextMenuStrip = menu,
            Visible = true
        };
        _notifyIcon.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left)
            {
                OpenHudRequested?.Invoke();
            }
            else if (e.Button == MouseButtons.Middle)
            {
                OpenRadialRequested?.Invoke();
            }
        };
    }

    public void RebuildWorkspaces(IReadOnlyList<WorkspaceMode> workspaces)
    {
        _modesMenu.DropDownItems.Clear();
        foreach (var ws in workspaces)
        {
            var captured = ws;
            _modesMenu.DropDownItems.Add($"{ws.Name} — {ws.Subtitle}", null, (_, _) => ActivateWorkspaceRequested?.Invoke(captured));
        }
    }

    public void SetStartupChecked(bool isChecked)
    {
        if (_startupItem.Checked != isChecked)
        {
            _startupItem.Checked = isChecked;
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
            _notifyIcon.BalloonTipTitle = title;
            _notifyIcon.BalloonTipText = text;
            _notifyIcon.BalloonTipIcon = ToolTipIcon.Info;
            _notifyIcon.ShowBalloonTip(4000);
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
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _trayIcon.Dispose();
    }
}
