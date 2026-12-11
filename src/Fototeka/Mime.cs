namespace Fototeka;

public static class Mime
{
    public static string ForFile(string ext) => ext.ToLowerInvariant() switch
    {
        ".html" => "text/html; charset=utf-8",
        ".css" => "text/css; charset=utf-8",
        ".js" => "text/javascript; charset=utf-8",
        ".svg" => "image/svg+xml",
        ".png" => "image/png",
        ".gif" => "image/gif",
        ".bmp" => "image/bmp",
        ".webp" => "image/webp",
        ".avif" => "image/avif",
        ".jpg" or ".jpeg" or ".jpe" => "image/jpeg",
        _ => "application/octet-stream",
    };

    public static string ForVideo(string ext) => ext.ToLowerInvariant() switch
    {
        ".webm" => "video/webm",
        ".mkv" => "video/x-matroska",
        ".avi" => "video/x-msvideo",
        ".wmv" => "video/x-ms-wmv",
        ".mpg" or ".mpeg" => "video/mpeg",
        ".mts" or ".m2ts" or ".ts" => "video/mp2t",
        ".3gp" or ".3gpp" => "video/3gpp",
        ".3g2" or ".3gpp2" => "video/3gpp2",
        _ => "video/mp4", // .mp4 .m4v .mov (H.264 MOV plays fine as mp4)
    };
}
