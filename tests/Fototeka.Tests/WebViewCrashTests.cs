using Microsoft.Web.WebView2.Core;
using Xunit;

namespace Fototeka.Tests;

/// <summary>After a WebView2 process dies the window must come back instead of showing a frozen picture (10.12.2026).</summary>
public class WebViewCrashTests
{
    [Theory]
    [InlineData(CoreWebView2ProcessFailedKind.BrowserProcessExited, MainWindow.RecoveryStep.Recreate)]
    [InlineData(CoreWebView2ProcessFailedKind.RenderProcessExited, MainWindow.RecoveryStep.Reload)]
    [InlineData(CoreWebView2ProcessFailedKind.RenderProcessUnresponsive, MainWindow.RecoveryStep.Reload)]
    [InlineData(CoreWebView2ProcessFailedKind.GpuProcessExited, MainWindow.RecoveryStep.None)]
    [InlineData(CoreWebView2ProcessFailedKind.FrameRenderProcessExited, MainWindow.RecoveryStep.None)]
    [InlineData(CoreWebView2ProcessFailedKind.UtilityProcessExited, MainWindow.RecoveryStep.None)]
    public void Recovery_step_per_failed_process(CoreWebView2ProcessFailedKind kind, MainWindow.RecoveryStep step) =>
        Assert.Equal(step, MainWindow.Recovery(kind));
}
