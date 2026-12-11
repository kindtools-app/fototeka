# Kindtools Fototeka – third-party components

Kindtools Fototeka uses the following components. Each is used under its own license; the license texts are at the
links given. Where a license (LGPL) lets you replace a library, its files are separate DLLs that the app unpacks at
run time, and the exact sources are available at the links below.

| Component | Used for | License |
|---|---|---|
| .NET, ASP.NET Core, WPF (Microsoft) | the app's runtime | MIT – https://github.com/dotnet/runtime |
| Microsoft Edge WebView2 SDK | the app's window content | Microsoft license – https://www.nuget.org/packages/Microsoft.Web.WebView2 |
| Magick.NET and ImageMagick (with libheif, libde265 and other delegates) | HEIC and other photo formats | Apache 2.0 / ImageMagick license; libheif and libde265 LGPL 3.0 – https://github.com/dlemstra/Magick.NET, https://imagemagick.org/script/license.php, https://github.com/strukturag/libheif, https://github.com/strukturag/libde265 |
| MetadataExtractor | reading EXIF and GPS data | Apache 2.0 – https://github.com/drewnoakes/metadata-extractor-dotnet |
| ONNX Runtime (Microsoft) | running the AI search model | MIT – https://github.com/microsoft/onnxruntime |
| CLIP ViT-B/32 (OpenAI) | AI search, image model | MIT – https://github.com/openai/CLIP |
| clip-ViT-B-32-multilingual-v1 (sentence-transformers) | AI search, text model | Apache 2.0 – https://huggingface.co/sentence-transformers/clip-ViT-B-32-multilingual-v1 |
| LibVLCSharp | video playback | LGPL 2.1 – https://code.videolan.org/videolan/LibVLCSharp |
| libVLC 3.0 and a small set of VLC plugins (VideoLAN) | video playback and video thumbnails | LGPL 2.1 or later – sources: https://download.videolan.org/vlc/ |
| Leaflet 1.9.4 | the map | BSD 2-Clause – https://github.com/Leaflet/Leaflet |
| Leaflet.heat and simpleheat | the map heatmap | BSD 2-Clause – https://github.com/Leaflet/Leaflet.heat |
| OpenStreetMap map tiles | the map background, loaded from tile.openstreetmap.org | © OpenStreetMap contributors, ODbL – https://www.openstreetmap.org/copyright |
