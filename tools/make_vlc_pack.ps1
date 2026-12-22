# Builds vlc\vlc-mini.zip: the part of a 64-bit VLC 3 that Fototeka needs for phone videos (MP4/MOV with HEVC or H.264
# and AAC): thumbnails (memory output) and the built-in player (Direct3D 11, WASAPI). Embedded in the exe (Fototeka.Vlc),
# so videos work without an installed VLC. Run again after a VLC update to refresh it:
#   powershell -ExecutionPolicy Bypass -File tools\make_vlc_pack.ps1 [-Vlc "C:\Program Files\VideoLAN\VLC"]
param([string]$Vlc = "C:\Program Files\VideoLAN\VLC")
$ErrorActionPreference = 'Stop'

$root = Split-Path $PSScriptRoot -Parent
$files = @(
  'libvlc.dll', 'libvlccore.dll', 'COPYING.txt', 'README.txt',
  'plugins\access\libfilesystem_plugin.dll',
  'plugins\stream_filter\libcache_read_plugin.dll', 'plugins\stream_filter\libprefetch_plugin.dll',
  'plugins\demux\libmp4_plugin.dll', 'plugins\demux\libes_plugin.dll',
  'plugins\packetizer\libpacketizer_hevc_plugin.dll', 'plugins\packetizer\libpacketizer_h264_plugin.dll',
  'plugins\packetizer\libpacketizer_mpeg4audio_plugin.dll', 'plugins\packetizer\libpacketizer_copy_plugin.dll',
  'plugins\codec\libavcodec_plugin.dll', 'plugins\codec\libd3d11va_plugin.dll',
  'plugins\d3d11\libdirect3d11_filters_plugin.dll',
  'plugins\video_output\libdirect3d11_plugin.dll', 'plugins\video_output\libdirect3d9_plugin.dll',
  'plugins\video_output\libdrawable_plugin.dll', # draws into our window; without it VLC opens a window of its own
  'plugins\video_output\libwingdi_plugin.dll', 'plugins\video_output\libvmem_plugin.dll',
  'plugins\video_chroma\libswscale_plugin.dll', 'plugins\video_chroma\libi420_nv12_plugin.dll',
  'plugins\video_chroma\libyuvp_plugin.dll',
  'plugins\video_chroma\libchain_plugin.dll', # joins rotation, scaling and colours; without it rotated videos have no thumbnail
  'plugins\video_filter\libtransform_plugin.dll',
  'plugins\audio_output\libmmdevice_plugin.dll', 'plugins\audio_output\libwasapi_plugin.dll',
  'plugins\audio_mixer\libfloat_mixer_plugin.dll', 'plugins\audio_mixer\libinteger_mixer_plugin.dll',
  'plugins\audio_filter\libsamplerate_plugin.dll', 'plugins\audio_filter\libscaletempo_plugin.dll',
  'plugins\audio_filter\libugly_resampler_plugin.dll', 'plugins\audio_filter\libaudio_format_plugin.dll',
  'plugins\audio_filter\libtrivial_channel_mixer_plugin.dll', 'plugins\audio_filter\libsimple_channel_mixer_plugin.dll'
)

$stage = Join-Path $root '_work\vlc-mini'
if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
foreach ($f in $files) {
  $src = Join-Path $Vlc $f
  if (-not (Test-Path $src)) { throw "Brak pliku VLC: $src" }
  $dst = Join-Path $stage $f
  New-Item -ItemType Directory -Force (Split-Path $dst) | Out-Null
  Copy-Item $src $dst
}
$ver = (Get-Item (Join-Path $Vlc 'libvlc.dll')).VersionInfo.ProductVersion
Set-Content (Join-Path $stage 'VERSION.txt') "VLC $ver (VideoLAN, https://www.videolan.org/vlc/ - zrodla: https://download.videolan.org/vlc/)" -Encoding ascii

$zip = Join-Path $root 'vlc\vlc-mini.zip'
New-Item -ItemType Directory -Force (Split-Path $zip) | Out-Null
if (Test-Path $zip) { Remove-Item $zip }
Add-Type -AssemblyName System.IO.Compression.FileSystem
[IO.Compression.ZipFile]::CreateFromDirectory($stage, $zip, [IO.Compression.CompressionLevel]::Optimal, $false)
Remove-Item $stage -Recurse -Force
'{0}: VLC {1}, {2:N1} MB' -f $zip, $ver, ((Get-Item $zip).Length / 1MB)
