# ZAT Menu Client

This package contains only the client companion plugin and its installer. BepInEx and the game's generated interop files are not included. Install the official BepInEx IL2CPP build for the game and launch the game once before installing this mod.

Run `ZATMenuClientInstaller.exe`. It checks Steam library locations first, then searches ready fixed and removable drives if needed. If multiple game installs are found, choose the one to use. The installer places the client plugin in `BepInEx\plugins\ZATMenuClient`; it does not modify the host-only mod.

The installer also accepts the game folder as an argument:

```bat
ZATMenuClientInstaller.exe "C:\Steam\steamapps\common\Zombie Apocalypse Together"
```

`install-client-mod.bat` remains available as a manual fallback and expects `ZATMenuClient.dll` beside it.

Install this package on every client. The host must separately run the host-only `ZATMenu.dll`; the F1/mod tab stays on the host.

To rebuild the self-contained Windows installer from the repository, run `build-installer.bat` in `ZATMenu.ClientInstaller`.
