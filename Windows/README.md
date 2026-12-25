# Gapless for Windows
Extract the full folder and open Gapless.exe on Windows 11 x64. Keep the runtime and Fonts directories beside it.
Use Open music folder, drag local files, or open an M3U8 playlist. Click a synced line to seek. Sidecar .lrc files override embedded lyrics.
The app stores its index, queue, favorites and settings in %LOCALAPPDATA%\\GaplessNative. It does not upload your library or search online for lyrics.
This independent Windows interface uses Windows App SDK, Windows MediaPlayer, TagLibSharp 2.3.0 (LGPL 2.1, https://github.com/mono/taglib-sharp), and Noto Sans Devanagari (see Fonts/OFL.txt).
Codec support depends on installed Windows codecs. Source and build instructions are in the windows-native branch of https://github.com/hannawilliams0717-png/gapless-g4music-nerd-stat. GPL-3.0, see COPYING.
To reproduce, use the Prepare application resources and Publish steps in .github/workflows/native.yml on Windows with .NET 8 and ImageMagick.
