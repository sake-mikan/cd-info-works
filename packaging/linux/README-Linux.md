# CD Info Works for Linux (test build)

This is a test build. The Windows version is the supported one.

It has been tried on Ubuntu 24.04 under WSL 2 with one USB drive: disc lookup, ripping to FLAC and WAV, and AccurateRip verification. Other distributions and drives are untested. Reports are welcome at [GitHub Issues](https://github.com/sake-mikan/cd-info-works/issues): please include your distribution, drive model and output format, and leave out email addresses and personal folder paths.

## Run

```sh
tar -xzf CDInfoWorks-<version>-linux-x64.tar.gz
cd CDInfoWorks-<version>-linux-x64
./cd-info-works
```

The .NET runtime is included, so nothing else needs installing. To list it in the application menu:

```sh
mkdir -p ~/.local/share/applications ~/.local/share/icons/hicolor/128x128/apps
sed "s|^Exec=.*|Exec=$PWD/cd-info-works|" cd-info-works.desktop > ~/.local/share/applications/cd-info-works.desktop
cp cd-info-works.png ~/.local/share/icons/hicolor/128x128/apps/
```

## Needs

- **Drive access.** Drives show up as `/dev/sr0`, `/dev/sr1`, and so on. Your user needs read access to them, usually by being in the `cdrom` group (`optical` on Arch): `sudo usermod -aG cdrom $USER`, then sign in again.
- **FFmpeg** for FLAC, MP3, AAC and the other compressed formats: install it with your package manager (`sudo apt install ffmpeg`). The app finds it on `PATH`. WAV works without it.
- An X11 or Wayland (XWayland) desktop.

## What is different from Windows

- Track playback, Windows Media Lossless, Player and Music Center for PC data, and the Recycle Bin are Windows only.
- The app tells you about new versions but does not install them. Download the new archive from the release page.
- Settings are kept in `~/.local/share/CDInfoWorks`.

## WSL

WSL has no optical drives of its own. To try ripping, attach a USB drive with [usbipd-win](https://github.com/dorssel/usbipd-win), which worked with the standard WSL kernel 6.6.87. Windows cannot use the drive while it is attached. Everything else (track information lookup, comparison, tag editing) works without a drive.
