# F.R.O.G. — *Fabuleux et Rocambolesquement Ostensiblement Génial*

Hub desktop **multiplateforme Linux & Windows** (.NET 9 + **Avalonia UI** — voir [Issue #1](https://github.com/TheoSR-Dev/frog-hub-linux/issues/1) pour la migration .NET 10) combinant :

- **Roue Radiale** : roues multi-profils (`Principal`, `Outils`) avec switch rapide à la molette, icônes natives (Win32 / FreeDesktop `.desktop`) et cœur central ouvrant le HUD F.R.O.G.
- **HUD Tactique Holographique** :
  - **Mode Compact** : barre de télémétrie en direct (CPU / RAM / Batterie / LM Studio / Pomodoro) + barre de recherche universelle (apps, notes Obsidian, calculs `= ...`) et commandes IA.
  - **Mode Command Center (`Tab`)** : jauges circulaires vectorielles, **Workspaces 1 clic** (`COURS`, `DEV`, `3D / CRÉA`, `GAMING`), **File d'approbation** (Bash/PowerShell, actions fichiers, escalade Antigravity), **Coffre Presse-papiers** (20 entrées épinglables), **Onglet Obsidian** et **Journal d'activité**.
- **Voix & Vision** : Push-to-Talk via Whisper local (`pw-record`/`parec`/`arecord` sur Linux, NAudio sur Windows) + TTS (`Piper` / `espeak-ng` / `spd-say` sur Linux, Windows SAPI sur Windows), capture de région (`spectacle` / `slurp`+`grim` / `scrot` sur Linux, overlay GDI sur Windows) pour LM Studio multimodal (`localhost:1234/v1`).
- **Réglages UI (`⚙`)** : éditeur visuel des roues radiales, modes, raccourcis, coffre Obsidian et démarrage auto (`~/.config/autostart/frog-hub.desktop` sous Linux, registre HKCU sous Windows) sans toucher au JSON.

---

## Prérequis Linux (recommandés)

- **.NET 9 SDK / Runtime**
- **Presse-papiers** : `wl-clipboard` (Wayland) ou `xclip`/`xsel` (X11)
- **Média & Audio** : `playerctl`, `wireplumber` (`wpctl`) ou `pactl`, `pipewire` (`pw-record` / `paplay`)
- **Capture d'écran Vision** : `spectacle` (KDE) ou `grim` + `slurp` (Wayland wlroots) ou `scrot` (X11)
- **Focus fenêtres & notifications** : `kdotool` (KDE Wayland) ou `wmctrl`/`xdotool` (X11), `libnotify` (`notify-send`)
- **TTS fallback** : `espeak-ng` ou `speech-dispatcher` (`spd-say`), ou `piper`

---

## Raccourcis globaux sous Linux (KDE Wayland, GNOME/Hyprland, X11)

Les raccourcis globaux sont enregistrés **automatiquement** au démarrage selon ton bureau :
1. **KDE Plasma (Wayland & X11)** : via D-Bus `org.kde.kglobalaccel` (activation immédiate, visibles dans *Configuration du système → Raccourcis → F.R.O.G. Hub*, support appui/relâchement pour le Push-to-Talk).
2. **GNOME / Hyprland / autres Wayland** : via `org.freedesktop.portal.GlobalShortcuts`.
3. **X11 générique** : via `libX11` (`XGrabKey`).

Raccourcis par défaut (modifiables dans `⚙ Réglages`) :
- `Ctrl+Shift+Space` / `Alt+J` : ouvrir/masquer le HUD
- `Alt+R` : ouvrir/fermer la Roue Radiale
- `Ctrl+Shift+S` : capture d'écran Vision
- `Ctrl+Alt+Space` : Push-to-Talk vocal (maintenir)

En complément, F.R.O.G. expose un **IPC CLI instantané** via socket Unix :

| Action | Commande à associer |
|---|---|
| Basculer le HUD | `FROG --toggle-hud` |
| Ouvrir le Command Center | `FROG --command-center` |
| Ouvrir / fermer la Roue Radiale | `FROG --radial` |
| Capture Vision | `FROG --capture` |
| Dictée vocale (start/stop) | `FROG --ptt-toggle` |
| Activer un Workspace | `FROG --workspace DEV` |

---

## Build, Tests & Publication

### Tests (Linux & Windows)
```bash
dotnet test tests/FrogHub.Tests/FrogHub.Tests.csproj -c Release
```

### Linux (`linux-x64`)
```bash
chmod +x launch.sh
./launch.sh
```

Ou manuellement :
```bash
dotnet publish FrogHub.csproj -c Release -r linux-x64 --no-self-contained \
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true \
  -p:DebugType=None -p:DebugSymbols=false -o publish/linux-x64
```

### Windows (`win-x64`)
```powershell
dotnet publish FrogHub.csproj -c Release -r win-x64 --no-self-contained -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=None -p:DebugSymbols=false -o publish
```
