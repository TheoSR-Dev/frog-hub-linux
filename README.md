# F.R.O.G. — *Fabuleux et Rocambolesquement Ostensiblement Génial*

Hub desktop Windows 10/11 unifié (.NET 10 WPF + WinForms Tray) combinant :
- **Roue Radiale** (`Clic molette` sur le bureau / barre des tâches) : roues multi-profils (`Principal`, `Outils`) avec switch rapide à la molette et cœur central ouvrant le HUD F.R.O.G.
- **HUD Tactique Holographique** (`Ctrl+Shift+Space`, `Alt+J`, glisser-déposer bord haut) :
  - **Mode Compact** : barre de télémétrie en direct (CPU / RAM / Batterie / LM Studio / Pomodoro) + barre de recherche universelle (apps, notes Obsidian, calculs `= ...`) et commandes IA.
  - **Mode Command Center (`Tab`)** : jauges circulaires vectorielles, **Workspaces 1 clic** (`COURS`, `DEV`, `3D / CRÉA`, `GAMING`), **File d'approbation** (PowerShell, actions fichiers, escalade Antigravity), **Coffre Presse-papiers** (20 entrées épinglables), **Onglet Obsidian** et **Journal d'activité**.
- **Voix & Vision** : Push-to-Talk (`Ctrl+Alt+Space`) via Whisper local + TTS (`Piper` / Windows SAPI), capture de région (`Ctrl+Shift+S`) pour LM Studio multimodal (`localhost:1234/v1`).
- **Réglages UI (`⚙`)** : éditeur visuel des roues radiales, modes, raccourcis, coffre Obsidian et démarrage auto sans toucher au JSON.

## Build & Publication

```powershell
dotnet test tests/FrogHub.Tests/FrogHub.Tests.csproj -c Release
dotnet publish FrogHub.csproj -c Release -r win-x64 --no-self-contained -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:IncludeAllContentForSelfExtract=true -p:DebugType=None -p:DebugSymbols=false -o publish
```
