Charlie Murder -> PS3 PKG builder
=================================

Turns YOUR Xbox 360 copy of Charlie Murder into a native PS3 package (.pkg) and an RPCS3 game folder, using cil2c
(a CIL-to-C compiler) and a reimplementation of the XNA framework. Nothing from the game is
included here: everything is built on your PC from the files you provide.

HOW TO USE
  1. Unzip this folder somewhere (a path without special characters is safest).
  2. Put XexTool.exe next to "Make Charlie Murder PKG.bat" (or pick it when asked).
     The game's executable is encrypted; this builder ships no keys, so you need your own
     XEX unpacker (xorloser's XexTool.exe, or an xexunpack-compatible tool).
  3. Drag your Charlie Murder Xbox Live Arcade package file (the STFS/LIVE file from your
     Xbox 360 or a backup of it), or a folder extracted from it, onto
     "Make Charlie Murder PKG.bat".
     (The version for the browser is made by the CellLink Game Builder, which has this builder in it.)
  4. Wait. The first run downloads the PS3 compiler (~500 MB, once) and takes a while;
     you get "Charlie Murder (PS3).pkg" and the folder "Charlie Murder (RPCS3)" next to your game file.
     Options (PowerShell, builder\build-pkg.ps1): -Target ps3|rpcs3, -Rpcs3Dir <your RPCS3 folder> (installs the
     game there), -OutDir, -NoAudio.

INSTALL ON THE PS3
  Copy the .pkg to a FAT32 USB stick (or send it over FTP), then on a PS3 with HEN or CFW:
  Package Manager > Install Package Files. In RPCS3: copy the RPCS3 folder's dev_hdd0 into your RPCS3 folder
  (or File > Install Packages/Raps/Edats with the .pkg).

PLAYING ONLINE
  Xbox LIVE Match > Quick Match finds open games on your home network. With the CellLink app set up for your PS3 or
  RPCS3, Quick Match also finds the games of everybody on your CellLink server, and friends can invite you.

REQUIREMENTS
  - Windows 10/11, 64-bit, ~8 GB free disk space
  - WSL (Windows Subsystem for Linux). If it is missing, the builder starts Windows' own
    installer (asks for admin rights); restart the PC afterwards and run again. Works with
    or without virtualization (WSL1 is used when WSL2 cannot start).
  - Optional, for sound: FFmpeg on your PATH (with the XMA2 decoder, which normal builds
    have, e.g. "winget install Gyan.FFmpeg"). Without it the game is built silent.

WHAT IT DOES
  extract the package -> decrypt the XEX (your tool) -> carve the .NET game assembly ->
  convert textures/fonts/effects/audio for the PS3 -> cil2c compiles the game to C ->
  ppu-gcc + PSL1GHT (in a WSL distro named CharlieMurderPS3) -> EBOOT.BIN -> .pkg

  Work files live in %LOCALAPPDATA%\CharlieMurderPS3 (re-used by later builds; delete the
  folder, and run "wsl --unregister CharlieMurderPS3", to remove everything).

Source and details: https://github.com/Gioooooooooo/charlie-murder-ps3
This is an unofficial fan project, not affiliated with Ska Studios or Microsoft.
