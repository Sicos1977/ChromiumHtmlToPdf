//
// DocumentHelper.cs
//
// Author: Kees van Spelde <sicos2002@hotmail.com>
//
// Copyright (c) 2017-2026 Magic-Sessions. (www.magic-sessions.com)
//
// Permission is hereby granted, free of charge, to any person obtaining a copy
// of this software and associated documentation files (the "Software"), to deal
// in the Software without restriction, including without limitation the rights
// to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
// copies of the Software, and to permit persons to whom the Software is
// furnished to do so, subject to the following conditions:
//
// The above copyright notice and this permission notice shall be included in
// all copies or substantial portions of the Software.
//
// THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
// IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
// FITNESS FOR A PARTICULAR PURPOSE AND NON INFRINGEMENT. IN NO EVENT SHALL THE
// AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
// LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
// OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN
// THE SOFTWARE.
//

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using AngleSharp;
using AngleSharp.Css.Dom;
using AngleSharp.Dom;
using AngleSharp.Html;
using AngleSharp.Html.Dom;
using AngleSharp.Io.Network;
using ChromiumHtmlToPdfLib.Exceptions;
using ChromiumHtmlToPdfLib.Loggers;
using ChromiumHtmlToPdfLib.Settings;
using Ganss.Xss;
using ImageMagick;
using File = System.IO.File;
using Stream = System.IO.Stream;

// ReSharper disable AccessToDisposedClosure

namespace ChromiumHtmlToPdfLib.Helpers;

/// <summary>
///     This class contains helper methods
/// </summary>
internal class DocumentHelper: IDisposable
{
    #region Fields
    /// <summary>
    ///     <see cref="Loggers.Logger"/>
    /// </summary>
    private readonly Logger? _logger;

    /// <summary>
    ///     The temp folder
    /// </summary>
    private readonly DirectoryInfo? _tempDirectory;

    /// <summary>
    ///     When <c>true</c> then caching is enabled on the <see cref="WebClient" />
    /// </summary>
    private readonly bool _useCache;

    /// <summary>
    ///     The cache directory when <see cref="_useCache"/> is set to <c>true</c>, otherwise <c>null</c>
    /// </summary>
    private readonly FileSystemInfo _cacheDirectory;

    /// <summary>
    ///     The cache size when <see cref="_cacheSize"/> is set to <c>true</c>, otherwise <c>null</c>
    /// </summary>
    private readonly long _cacheSize;

    /// <summary>
    ///     The web proxy to use when downloading
    /// </summary>
    private readonly IWebProxy? _webProxy;

    /// <summary>
    ///     When set then this timeout is used for loading images, <c>null</c> when no timeout is needed
    /// </summary>
    private readonly int _imageLoadTimeout;

    /// <summary>
    ///     Used when mediaTimeout is set
    /// </summary>
    private Stopwatch? _stopwatch;
    #endregion

    #region Properties
    private FileCacheHandler FileCacheHandler
    {
        get
        {
            // ReSharper disable once InconsistentlySynchronizedField
            var httpClientHandler = new FileCacheHandler(_useCache, _cacheDirectory, _cacheSize, _logger)
            {
                ServerCertificateCustomValidationCallback = (_, _, _, _) => true
            };

            if (_webProxy != null)
                httpClientHandler.Proxy = _webProxy;

            return httpClientHandler;
        }
    }

    /// <summary>
    ///     Used by Angle Sharp to download the webpage
    /// </summary>
    private IConfiguration Config =>
        Configuration.Default
            .With(new HttpClientRequester(new HttpClient(FileCacheHandler)))
            .WithTemporaryCookies()
            .WithDefaultLoader()
            .WithCss();

    /// <summary>
    ///     Returns the time left when <see cref="_imageLoadTimeout" /> has been set
    /// </summary>
    private int TimeLeft
    {
        get
        {
            if (_imageLoadTimeout == 0)
                return 0;

            var result = _imageLoadTimeout - _stopwatch!.ElapsedMilliseconds;

            if (result > 0) 
                return (int)result;

            _stopwatch.Stop();
            result = 0;

            return (int)result;
        }
    }
    #endregion

    #region Constructor
    /// <summary>
    ///     Makes this object and sets its needed properties
    /// </summary>
    /// <param name="tempDirectory">When set then this directory will be used for temporary files</param>
    /// <param name="useCache">When <c>true</c> then caching is enabled on the <see cref="WebClient" /></param>
    /// <param name="cacheDirectory">The cache directory when <paramref name="useCache"/> is set to <c>true</c>, otherwise <c>null</c></param>
    /// <param name="cacheSize">The cache size when <paramref name="useCache"/> is set to <c>true</c>, otherwise <c>null</c></param>
    /// <param name="webProxy">The web proxy to use when downloading</param>
    /// <param name="imageLoadTimeout">When set then this timeout is used for loading images, <c>null</c> when no timeout is needed</param>
    /// <param name="logger"><see cref="Logger"/></param>
    public DocumentHelper(
        DirectoryInfo? tempDirectory,
        bool useCache,
        FileSystemInfo cacheDirectory,
        long cacheSize,
        IWebProxy? webProxy,
        int? imageLoadTimeout,
        Logger? logger)
    {
        _tempDirectory = tempDirectory;
        _useCache = useCache;
        _cacheDirectory = cacheDirectory;
        _cacheSize = cacheSize;
        _webProxy = webProxy;
        _logger = logger;

        if (useCache)
            _logger?.Info("Setting cache directory to '{path}' with a size of {size}", cacheDirectory.FullName, FileManager.GetFileSizeString(cacheSize, CultureInfo.InvariantCulture));

        if (!imageLoadTimeout.HasValue) return;
        _imageLoadTimeout = imageLoadTimeout.Value;
        _logger?.Info("Setting image load timeout to '{timeout}' milliseconds", _imageLoadTimeout);
    }
    #endregion

    #region ParseValue
    /// <summary>
    ///     Parses the value from the given value
    /// </summary>
    /// <param name="value"></param>
    /// <returns></returns>
    private int ParseValue(string value)
    {
        value = value.Replace("px", string.Empty);
        value = value.Replace(" ", string.Empty);
        return int.TryParse(value, out var result) ? result : 0;
    }
    #endregion

    #region SanitizeHtmlAsync
    /// <summary>
    ///     Sanitizes the HTML by removing all forbidden elements
    /// </summary>
    /// <param name="inputUri">The uri of the webpage</param>
    /// <param name="sanitizer">
    ///     <see cref="HtmlSanitizer" />
    /// </param>
    /// <param name="safeUrls">A list of safe URL's</param>
    /// <param name="cancellationToken"><see cref="CancellationToken"/></param>
    /// <param name="isMhtml">Use the isolated full-document policy for extracted MHTML.</param>
    /// <returns></returns>
    public async Task<SanitizeHtmlResult> SanitizeHtmlAsync(ConvertUri inputUri, HtmlSanitizer? sanitizer, List<string> safeUrls, CancellationToken cancellationToken, bool isMhtml = false)
    {
#if (NETSTANDARD2_0)
        using var webpage = inputUri.IsFile ? OpenFileStream(inputUri.OriginalString) : await OpenDownloadStream(inputUri, false, cancellationToken).ConfigureAwait(false);
#else
        await using var webpage = inputUri.IsFile ? OpenFileStream(inputUri.OriginalString) : await OpenDownloadStream(inputUri, false, cancellationToken).ConfigureAwait(false);
#endif
        var htmlChanged = false;
        var context = BrowsingContext.New(isMhtml ? Configuration.Default.WithCss() : Config);

        IDocument document;

        try
        {
            document = inputUri.Encoding != null
                ? await context.OpenAsync(m => m.Content(webpage).Header("Content-Type", $"text/html; charset={inputUri.Encoding.WebName}").Address(inputUri.ToString()), cancel: cancellationToken).ConfigureAwait(false)
                : await context.OpenAsync(m => m.Content(webpage).Address(inputUri.ToString()), cancel: cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (isMhtml && cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            _logger?.Error(exception, "Exception occurred in AngleSharp: {exception}", ExceptionHelpers.GetInnerException(exception));
            if (isMhtml)
                throw new ConversionException("Could not parse extracted MHTML for sanitization.", exception);
            return new SanitizeHtmlResult(false, inputUri, safeUrls);
        }

        _logger?.Info("Sanitizing HTML");

        sanitizer = isMhtml ? CreateMhtmlSanitizer() : sanitizer ?? new HtmlSanitizer();

        void OnSanitizerOnFilterUrl(object? _, FilterUrlEventArgs args)
        {
            if (args.OriginalUrl == args.SanitizedUrl) return;
            _logger?.Warn("URL sanitized from '{sourceUrl}' to '{sanitizedUrl}'", args.OriginalUrl, args.SanitizedUrl);
            htmlChanged = true;
        }

        void OnSanitizerOnRemovingAtRule(object? _, RemovingAtRuleEventArgs args)
        {
            _logger?.Warn("Removing CSS at-rule '{rule}' from tag '{tag}'", args.Rule.CssText, args.Tag.TagName);
            htmlChanged = true;
        }

        void OnSanitizerOnRemovingAttribute(object? _, RemovingAttributeEventArgs args)
        {
            _logger?.Warn("Removing attribute '{attr}' from tag '{tag}', reason '{reason}'", args.Attribute.Name, args.Tag.TagName, args.Reason);
            htmlChanged = true;
        }

        void OnSanitizerOnRemovingComment(object? _, RemovingCommentEventArgs args)
        {
            _logger?.Info("Removing comment '{comment}'", args.Comment.TextContent);
            htmlChanged = true;
        }

        void OnSanitizerOnRemovingCssClass(object? _, RemovingCssClassEventArgs args)
        {
            _logger?.Warn("Removing CSS class '{class}' from tag '{tag}', reason '{reason}'", args.CssClass, args.Tag.TagName, args.Reason);
            htmlChanged = true;
        }

        void OnSanitizerOnRemovingStyle(object? _, RemovingStyleEventArgs args)
        {
            _logger?.Warn("Removing style '{style}' from tag '{tag}', reason '{reason}'", args.Style.Name, args.Tag.TagName, args.Reason);
            htmlChanged = true;
        }

        void OnSanitizerOnRemovingTag(object? _, RemovingTagEventArgs args)
        {
            _logger?.Warn("Removing tag '{tag}', reason '{reason}'", args.Tag.TagName, args.Reason);
            htmlChanged = true;
            if (isMhtml && MhtmlDiscardContents.Contains(args.Tag.LocalName))
                foreach (var child in args.Tag.ChildNodes.ToArray())
                    args.Tag.RemoveChild(child);
        }

        try
        {
            sanitizer.FilterUrl += OnSanitizerOnFilterUrl;
            sanitizer.RemovingAtRule += OnSanitizerOnRemovingAtRule;
            sanitizer.RemovingAttribute += OnSanitizerOnRemovingAttribute;
            sanitizer.RemovingComment += OnSanitizerOnRemovingComment;
            sanitizer.RemovingCssClass += OnSanitizerOnRemovingCssClass;
            sanitizer.RemovingStyle += OnSanitizerOnRemovingStyle;
            sanitizer.RemovingTag += OnSanitizerOnRemovingTag;

            if (document is not IHtmlDocument htmlDocument)
                throw new InvalidCastException("Could not cast document to IHtmlDocument");

            if (isMhtml)
            {
                var inputDirectory = Path.GetDirectoryName(Path.GetFullPath(inputUri.LocalPath))!;
                var baseUri = new Uri(inputUri.AbsoluteUri);
                var pathComparison = Path.DirectorySeparatorChar == '\\' ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
                foreach (var link in htmlDocument.QuerySelectorAll("link"))
                {
                    var href = link.GetAttribute("href");
                    if (string.IsNullOrWhiteSpace(href) ||
                        !Uri.TryCreate(baseUri, href, out var target) || !target.IsFile ||
                        !string.Equals(Path.GetDirectoryName(target.LocalPath), inputDirectory, pathComparison) ||
                        !File.Exists(target.LocalPath) ||
                        (File.GetAttributes(target.LocalPath) & FileAttributes.ReparsePoint) != 0)
                    {
                        _logger?.Warn("Removing MHTML link with non-local or unavailable target '{href}'", href);
                        link.Remove();
                        continue;
                    }

                    link.SetAttribute("href", Uri.EscapeDataString(Path.GetFileName(target.LocalPath)) + target.Query + target.Fragment);
                }

                // Data is never enabled as a general URI scheme: only validated image src values
                // are restored after the sanitizer has processed all HTML and CSS URLs.
                var images = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var image in htmlDocument.QuerySelectorAll("img[src]"))
                {
                    var source = image.GetAttribute("src")!;
                    if (!SafeRasterDataUri.IsMatch(source)) continue;
                    var placeholder = "mhtml-image-" + Guid.NewGuid().ToString("N");
                    images.Add(placeholder, source);
                    image.SetAttribute("src", placeholder);
                }

                using var writer = new StringWriter();
                document.ToHtml(writer, new HtmlMarkupFormatter());
                var sanitizedHtml = sanitizer.SanitizeDocument(writer.ToString());
                document = await context.OpenAsync(m => m.Content(sanitizedHtml).Address(inputUri.ToString()), cancel: cancellationToken).ConfigureAwait(false);
                if (document.QuerySelector("link[href]") != null)
                    _logger?.Warn("Local MHTML link resources are retained for page layout but their contents are not sanitized; use network restrictions and an isolated environment for untrusted archives");
                var frames = document.QuerySelectorAll("iframe");
                if (frames.Length > 0)
                {
                    _logger?.Warn("MHTML iframes are retained in a restrictive sandbox; their documents are not sanitized and may load external resources");
                    foreach (var frame in frames)
                        frame.SetAttribute("sandbox", string.Empty);
                }
                foreach (var image in document.QuerySelectorAll("img[src]"))
                {
                    var source = image.GetAttribute("src")!;
                    if (images.TryGetValue(source, out var original))
                        image.SetAttribute("src", original);
                }
            }
            else
            {
                sanitizer.SanitizeDom(htmlDocument);

                if (!htmlChanged)
                {
                    _logger?.Info("HTML did not need any sanitization");
                    return new SanitizeHtmlResult(false, inputUri, safeUrls);
                }
            }
        }
        catch (OperationCanceledException) when (isMhtml && cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            _logger?.Error(exception, "Exception occurred in HtmlSanitizer: {exception}", ExceptionHelpers.GetInnerException(exception));
            if (isMhtml)
                throw new ConversionException("Could not sanitize extracted MHTML.", exception);
            return new SanitizeHtmlResult(false, inputUri, safeUrls);
        }
        finally
        {
            sanitizer.FilterUrl -= OnSanitizerOnFilterUrl;
            sanitizer.RemovingAtRule -= OnSanitizerOnRemovingAtRule;
            sanitizer.RemovingAttribute -= OnSanitizerOnRemovingAttribute;
            sanitizer.RemovingComment -= OnSanitizerOnRemovingComment;
            sanitizer.RemovingCssClass -= OnSanitizerOnRemovingCssClass;
            sanitizer.RemovingStyle -= OnSanitizerOnRemovingStyle;
            sanitizer.RemovingTag -= OnSanitizerOnRemovingTag;
        }

        _logger?.Info("HTML sanitized");

        var sanitizedOutputFile = GetTempFile(".htm");
        var outputUri = new ConvertUri(sanitizedOutputFile, inputUri.Encoding);
        var url = outputUri.ToString();
        _logger?.Info("Adding url '{url}' to the safe url list", url);
        safeUrls.Add(url);

        try
        {
            if (document.BaseUrl != null && document.BaseUrl.Scheme.StartsWith("file"))
            {
                //var images = document.DocumentElement.Descendants().OfType<IHtmlImageElement>()
                //    .Where(x => x.NodeType == NodeType.Element);

                var images = document.DocumentElement.Descendants()
                    .Where(x => x.NodeType == NodeType.Element)
                    .OfType<IHtmlImageElement>();

                foreach (var image in images)
                {
                    var sourceAttribute = image.GetAttribute("src");
                    if (isMhtml && (sourceAttribute == null || sourceAttribute.StartsWith("data:", StringComparison.OrdinalIgnoreCase)))
                        continue;

                    var src = image.Source;

                    if (src == null) continue;

                    if (src.StartsWith("http://", StringComparison.InvariantCultureIgnoreCase) ||
                        src.StartsWith("https://", StringComparison.InvariantCultureIgnoreCase)) continue;

                    _logger?.Info("Updating image source to '{url}' and adding it to the safe url list", src);
                    safeUrls.Add(src);
                    image.Source = src;
                }
            }

            _logger?.Info("Writing sanitized webpage to '{path}'", sanitizedOutputFile);

#if (NETSTANDARD2_0)
            using var fileStream = new FileStream(sanitizedOutputFile, FileMode.CreateNew, FileAccess.Write);
#else
            await using var fileStream = new FileStream(sanitizedOutputFile, FileMode.CreateNew, FileAccess.Write);
#endif
            if (inputUri.Encoding != null)
            {
#if (NETSTANDARD2_0)
                using var textWriter = new StreamWriter(fileStream, inputUri.Encoding);
#else
                await using var textWriter = new StreamWriter(fileStream, inputUri.Encoding);
#endif
                document.ToHtml(textWriter, new HtmlMarkupFormatter());
            }
            else
            {
#if (NETSTANDARD2_0)
                using var textWriter = new StreamWriter(fileStream);
#else
                await using var textWriter = new StreamWriter(fileStream);
#endif
                document.ToHtml(textWriter, new HtmlMarkupFormatter());
            }

            _logger?.Info("Sanitized webpage written");
            return new SanitizeHtmlResult(true, outputUri, safeUrls);
        }
        catch (Exception exception)
        {
            _logger?.Error(exception, "Could not write new html file '{path}', error: {exception}", sanitizedOutputFile, ExceptionHelpers.GetInnerException(exception));
            if (isMhtml)
                throw new ConversionException("Could not write sanitized MHTML.", exception);
            return new SanitizeHtmlResult(false, inputUri, safeUrls);
        }
    }
    #endregion

    #region MHTML sanitizer
    private static readonly HashSet<string> MhtmlDiscardContents = new(StringComparer.OrdinalIgnoreCase)
    {
        "script", "object", "embed", "applet", "base", "meta", "svg", "math", "template", "noscript"
    };

    private static readonly Regex SafeRasterDataUri = new(
        @"\Adata:image/(?:png|jpeg|gif|webp)(?:;base64)?,", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static HtmlSanitizer CreateMhtmlSanitizer()
    {
        var sanitizer = new HtmlSanitizer { KeepChildNodes = true };
        foreach (var tag in new[] { "html", "head", "body", "style", "link", "iframe" })
            sanitizer.AllowedTags.Add(tag);
        foreach (var tag in MhtmlDiscardContents)
            sanitizer.AllowedTags.Remove(tag);
        sanitizer.AllowedAttributes.Add("class");
        sanitizer.AllowedSchemes.Add("cid");
        foreach (var property in new[]
                 {
                     "display", "flex", "flex-direction", "justify-content", "align-items", "grid",
                     "grid-template-columns", "gap", "position", "top", "left", "right", "bottom",
                     "z-index", "box-sizing"
                 })
            sanitizer.AllowedCssProperties.Add(property);
        return sanitizer;
    }
    #endregion

    #region DisableLinks
    /// <summary>
    ///     Makes all or specific <c>&lt;a&gt;</c> anchor tags in the given <paramref name="document" />
    ///     completely non-clickable and inactive. This works for plain text links, links that are
    ///     styled as buttons (e.g. Bootstrap/Tailwind) and links that wrap other elements such as
    ///     images or <c>div</c>'s.
    /// </summary>
    /// <remarks>
    ///     The whole document is walked only once (via a single <c>QuerySelectorAll</c> call) so that
    ///     this method can be combined with other DOM operations (e.g. <see cref="SanitizeHtmlAsync" />)
    ///     without iterating over the HTML multiple times.
    /// </remarks>
    /// <param name="document">The <see cref="IHtmlDocument" /> to modify</param>
    /// <param name="linkBlacklist">
    ///     A list of regular expressions that determine which links need to be disabled (use * as a
    ///     wildcard). When <c>null</c> or empty then <b>all</b> links are disabled.
    /// </param>
    /// <returns><c>true</c> when at least one link has been disabled, otherwise <c>false</c></returns>
    public bool DisableLinks(IHtmlDocument document, List<string>? linkBlacklist)
    {
        const string disableStyle = "pointer-events: none; cursor: default;";
        var disabledAny = false;

        // Walk the document only once
        foreach (var anchor in document.QuerySelectorAll("a"))
        {
            var href = anchor.GetAttribute("href");

            // When a blacklist is supplied only disable the links that match it,
            // otherwise disable every link
            if (linkBlacklist is { Count: > 0 })
            {
                string? matchedPattern = null;

                if (href != null && (string.IsNullOrEmpty(href) || !RegularExpression.IsRegExMatch(linkBlacklist, href, out matchedPattern)))
                    continue;

                _logger?.Info("The link '{href}' has been disabled because it matched link blacklist pattern '{pattern}'", href, matchedPattern);
            }
            else
            {
                _logger?.Info("The link '{href}' has been disabled", href ?? string.Empty);
            }

            // Remove the href so the link no longer navigates anywhere
            anchor.RemoveAttribute("href");

            // Merge the inline CSS so that hover effects and clicks are fully ignored by the browser,
            // keeping any already present inline styles intact
            var style = anchor.GetAttribute("style");
            if (string.IsNullOrWhiteSpace(style))
            {
                anchor.SetAttribute("style", disableStyle);
            }
            else
            {
                var trimmed = style.TrimEnd();
                if (!trimmed.EndsWith(";"))
                    trimmed += ";";
                anchor.SetAttribute("style", trimmed + " " + disableStyle);
            }

            // Block keyboard navigation
            anchor.SetAttribute("tabindex", "-1");

            // Keep accessibility (A11y) intact by signalling that this is no longer an interactive element
            anchor.SetAttribute("role", "presentation");
            anchor.SetAttribute("aria-disabled", "true");

            disabledAny = true;
        }

        return disabledAny;
    }
    #endregion

    #region DisableLinksAsync
    /// <summary>
    ///     Opens the webpage, disables all or specific links (see <see cref="DisableLinks" />) and,
    ///     when something changed, writes the modified HTML to a new temporary file.
    /// </summary>
    /// <param name="inputUri">The uri of the webpage</param>
    /// <param name="linkBlacklist">
    ///     A list of regular expressions that determine which links need to be disabled (use * as a
    ///     wildcard). When <c>null</c> or empty then <b>all</b> links are disabled.
    /// </param>
    /// <param name="cancellationToken"><see cref="CancellationToken"/></param>
    /// <returns><see cref="DisableLinksResult"/></returns>
    public async Task<DisableLinksResult> DisableLinksAsync(ConvertUri inputUri, List<string>? linkBlacklist, CancellationToken cancellationToken)
    {
#if (NETSTANDARD2_0)
        using var webpage = inputUri.IsFile ? OpenFileStream(inputUri.OriginalString) : await OpenDownloadStream(inputUri, false, cancellationToken).ConfigureAwait(false);
#else
        await using var webpage = inputUri.IsFile ? OpenFileStream(inputUri.OriginalString) : await OpenDownloadStream(inputUri, false, cancellationToken).ConfigureAwait(false);
#endif
        using var context = BrowsingContext.New(Config);
        IDocument document;

        try
        {
            // ReSharper disable AccessToDisposedClosure
            document = inputUri.Encoding != null
                ? await context.OpenAsync(m => m.Content(webpage).Header("Content-Type", $"text/html; charset={inputUri.Encoding.WebName}").Address(inputUri.ToString()), cancel: cancellationToken).ConfigureAwait(false)
                : await context.OpenAsync(m => m.Content(webpage).Address(inputUri.ToString()), cancel: cancellationToken).ConfigureAwait(false);
            // ReSharper restore AccessToDisposedClosure

            if (document is not IHtmlDocument htmlDocument)
                throw new InvalidCastException("Could not cast document to IHtmlDocument");

            _logger?.Info("Disabling links");

            if (!DisableLinks(htmlDocument, linkBlacklist))
            {
                _logger?.Info("No links needed to be disabled");
                return new DisableLinksResult(false, inputUri);
            }
        }
        catch (Exception exception)
        {
            _logger?.Error(exception, "Exception occurred in AngleSharp: '{exception}'", ExceptionHelpers.GetInnerException(exception));
            return new DisableLinksResult(false, inputUri);
        }

        var outputFile = GetTempFile(".htm");
        var outputUri = new ConvertUri(outputFile, inputUri.Encoding);

        try
        {
            _logger?.Info("Writing changed webpage to '{path}'", outputFile);

#if (NETSTANDARD2_0)
            using var fileStream = new FileStream(outputFile, FileMode.CreateNew, FileAccess.Write);
#else
            await using var fileStream = new FileStream(outputFile, FileMode.CreateNew, FileAccess.Write);
#endif
            if (inputUri.Encoding != null)
            {
#if (NETSTANDARD2_0)
                using var textWriter = new StreamWriter(fileStream, inputUri.Encoding);
#else
                await using var textWriter = new StreamWriter(fileStream, inputUri.Encoding);
#endif
                document.ToHtml(textWriter, new HtmlMarkupFormatter());
            }
            else
            {
#if (NETSTANDARD2_0)
                using var textWriter = new StreamWriter(fileStream);
#else
                await using var textWriter = new StreamWriter(fileStream);
#endif
                document.ToHtml(textWriter, new HtmlMarkupFormatter());
            }

            _logger?.Info("Changed webpage written");
            return new DisableLinksResult(true, outputUri);
        }
        catch (Exception exception)
        {
            _logger?.Error(exception, "Could not write new html file '{path}', error: {exception}", outputFile, ExceptionHelpers.GetInnerException(exception));
            return new DisableLinksResult(false, inputUri);
        }
    }
    #endregion

    #region ResetTimeout
    internal void ResetTimeout()
    {
        if (_imageLoadTimeout == 0)
            return;

        _stopwatch?.Stop();
        _stopwatch = Stopwatch.StartNew();
    }
    #endregion

    #region FitPageToContentAsync
    /// <summary>
    ///     Opens the webpage and adds code to make it fit the page
    /// </summary>
    /// <param name="inputUri">The uri of the webpage</param>
    /// <param name="cancellationToken"><see cref="CancellationToken"/></param>
    /// <returns><see cref="FitPageToContentResult"/></returns>
    public async Task<FitPageToContentResult> FitPageToContentAsync(ConvertUri inputUri, CancellationToken cancellationToken)
    {
#if (NETSTANDARD2_0)
        using var webpage = inputUri.IsFile ? OpenFileStream(inputUri.OriginalString) : await OpenDownloadStream(inputUri, false, cancellationToken).ConfigureAwait(false);
#else
        await using var webpage = inputUri.IsFile ? OpenFileStream(inputUri.OriginalString) : await OpenDownloadStream(inputUri, false, cancellationToken).ConfigureAwait(false);
#endif

        using var context = BrowsingContext.New(Config);
        IDocument document;

        try
        {
            // ReSharper disable AccessToDisposedClosure
            document = inputUri.Encoding != null
                ? await context.OpenAsync(m => m.Content(webpage).Header("Content-Type", $"text/html; charset={inputUri.Encoding.WebName}").Address(inputUri.ToString()), cancel: cancellationToken).ConfigureAwait(false)
                : await context.OpenAsync(m => m.Content(webpage).Address(inputUri.ToString()), cancel: cancellationToken).ConfigureAwait(false);
            // ReSharper restore AccessToDisposedClosure

            if (document is not Document htmlElementDocument)
                throw new InvalidCastException("Could not cast document to Document");

            var styleElement = new HtmlElement(htmlElementDocument, "style")
            {
                InnerHtml = "html, body " + Environment.NewLine +
                            "{" + Environment.NewLine +
                            "   width: fit-content;" + Environment.NewLine +
                            "   height: fit-content;" + Environment.NewLine +
                            "   margin: 0px;" + Environment.NewLine +
                            "   padding: 0px;" + Environment.NewLine +
                            "}" + Environment.NewLine
            };


            if (document.Head != null)
            {
                document.Head.AppendElement(styleElement);

                var pageStyleElement = new HtmlElement(htmlElementDocument, "style")
                {
                    Id = "pagestyle",
                    InnerHtml = "@page " + Environment.NewLine +
                                "{ " + Environment.NewLine +
                                "   size: 595px 842px ; " + Environment.NewLine +
                                "   margin: 0px " + Environment.NewLine +
                                "}" + Environment.NewLine
                };

                document.Head.AppendElement(pageStyleElement);
            }

            var pageElement = new HtmlElement(htmlElementDocument, "script")
            {
                InnerHtml = "window.onload = function () {" + Environment.NewLine +
                            "" + Environment.NewLine +
                            "   var page = document.getElementsByTagName('html')[0];" + Environment.NewLine +
                            "   var pageInfo = window.getComputedStyle(page);" + Environment.NewLine + "" +
                            Environment.NewLine +
                            "   var height = parseInt(pageInfo.height) + 10 + 'px';" + Environment.NewLine +
                            "" + Environment.NewLine +
                            "   var pageCss = '@page { size: ' + pageInfo.width + ' ' + height + '; margin: 0; }'" +
                            Environment.NewLine +
                            "   document.getElementById('pagestyle').innerHTML = pageCss;" + Environment.NewLine +
                            "}" + Environment.NewLine
            };

            document.Body?.AppendElement(pageElement);
        }
        catch (Exception exception)
        {
            _logger?.Error(exception, "Exception occurred in AngleSharp: {exception}", ExceptionHelpers.GetInnerException(exception));
            return new FitPageToContentResult(false, inputUri);
        }

        var outputFile = GetTempFile(".htm");
        var outputUri = new ConvertUri(outputFile, inputUri.Encoding);

        try
        {
            _logger?.Info("Writing changed webpage to '{path}'", outputFile);

#if (NETSTANDARD2_0)
            using var fileStream = new FileStream(outputFile, FileMode.CreateNew, FileAccess.Write);
#else
            await using var fileStream = new FileStream(outputFile, FileMode.CreateNew, FileAccess.Write);
#endif
            if (inputUri.Encoding != null)
            {
#if (NETSTANDARD2_0)
                using var textWriter = new StreamWriter(fileStream, inputUri.Encoding);
#else
                await using var textWriter = new StreamWriter(fileStream, inputUri.Encoding);
#endif
                document.ToHtml(textWriter, new HtmlMarkupFormatter());
            }
            else
            {
#if (NETSTANDARD2_0)
                using var textWriter = new StreamWriter(fileStream);
#else
                await using var textWriter = new StreamWriter(fileStream);
#endif
                document.ToHtml(textWriter, new HtmlMarkupFormatter());
            }

            _logger?.Info("Changed webpage written");
            return new FitPageToContentResult(true, outputUri);
        }
        catch (Exception exception)
        {
            _logger?.Error(exception, "Could not write new html file '{path}', error: {exception}", outputFile, ExceptionHelpers.GetInnerException(exception));
            return new FitPageToContentResult(false, inputUri);
        }
    }
    #endregion

    #region ValidateImagesAsync
    /// <summary>
    ///     Validates all images if they are rotated correctly (when <paramref name="rotate" /> is set
    ///     to <c>true</c>) and fit on the given <paramref name="pageSettings" />.
    ///     If an image does need to be rotated or does not fit then a local copy is made of
    ///     the <paramref name="inputUri" /> file.
    /// </summary>
    /// <param name="inputUri">The uri of the webpage</param>
    /// <param name="resize">When set to <c>true</c> then an image is resized when needed</param>
    /// <param name="rotate">
    ///     When set to <c>true</c> then the EXIF information of an
    ///     image is read and when needed the image is automatic rotated
    /// </param>
    /// <param name="pageSettings"><see cref="PageSettings" /></param>
    /// <param name="safeUrls">A list with URL's that are safe to load</param>
    /// <param name="urlBlacklist">A list of URL's that need to be blocked (use * as a wildcard)</param>
    /// <param name="cancellationToken"><see cref="CancellationToken"/></param>
    /// <returns>Returns <c>false</c> when the images dit not fit the page, otherwise <c>true</c></returns>
    /// <exception cref="WebException">Raised when the webpage from <paramref name="inputUri" /> could not be downloaded</exception>
    public async Task<ValidateImagesResult> ValidateImagesAsync(
        ConvertUri inputUri,
        bool resize,
        bool rotate,
        PageSettings pageSettings,
        List<string> safeUrls,
        List<string>? urlBlacklist,
        CancellationToken cancellationToken)
    {
        // System.Drawing's Graphics.FromHwnd is Windows-only, use a fixed 96 DPI so that the
        // calculation stays cross-platform and does not depend on a display being present
        const double dpi = 96d;
#if (NETSTANDARD2_0)
        using var webpage = inputUri.IsFile ? OpenFileStream(inputUri.OriginalString) : await OpenDownloadStream(inputUri, false, cancellationToken).ConfigureAwait(false);
#else
        await using var webpage = inputUri.IsFile ? OpenFileStream(inputUri.OriginalString) : await OpenDownloadStream(inputUri, false, cancellationToken).ConfigureAwait(false);
#endif

        _logger?.Info("Using a fixed DPI of '{dpi}' for image calculations", dpi);
        var maxWidth = (pageSettings.PaperWidth - pageSettings.MarginLeft - pageSettings.MarginRight) * dpi;
        var maxHeight = (pageSettings.PaperHeight - pageSettings.MarginTop - pageSettings.MarginBottom) * dpi;
        _logger?.Info("Calculated maximum width '{maxWidth}' and height '{maxHeight}' for image", maxWidth, maxHeight);

        string? localDirectory = null;

        if (inputUri.IsFile)
            localDirectory = Path.GetDirectoryName(inputUri.OriginalString);

        var htmlChanged = false;
        var context = BrowsingContext.New(Config);
        IDocument document;

        try
        {
            document = inputUri.Encoding != null
                // ReSharper disable AccessToDisposedClosure
                ? await context.OpenAsync(m => m.Content(webpage).Header("Content-Type", $"text/html; charset={inputUri.Encoding.WebName}").Address(inputUri.ToString()), cancel: cancellationToken).ConfigureAwait(false)
                : await context.OpenAsync(m => m.Content(webpage).Address(inputUri.ToString()), cancel: cancellationToken).ConfigureAwait(false);
                // ReSharper restore AccessToDisposedClosure
        }
        catch (Exception exception)
        {
            _logger?.Error(exception, "Exception occurred in AngleSharp: '{exception}'", ExceptionHelpers.GetInnerException(exception));
            return new ValidateImagesResult(false, inputUri);
        }

        _logger?.Info("Validating all images if they need to be rotated and if they fit the page");
        var unchangedImages = new List<IHtmlImageElement>();
        var absoluteUri = inputUri.AbsoluteUri[..(inputUri.AbsoluteUri.LastIndexOf('/') + 1)];

        // ReSharper disable once PossibleInvalidCastExceptionInForeachLoop
        foreach (var htmlImage in document.Images)
        {
            var imageChanged = false;

            if (string.IsNullOrWhiteSpace(htmlImage.Source))
            {
                _logger?.Warn("HTML image tag '{tag}' has no image source '{source}'", htmlImage.TagName, htmlImage.Source);
                continue;
            }

            IMagickImage<byte>? image = null;

            var source = htmlImage.Source!.Contains("?") ? htmlImage.Source.Split('?')[0] : htmlImage.Source;
            var isSafeUrl = safeUrls.Contains(source);
            var isAbsoluteUri = source.StartsWith(absoluteUri, StringComparison.InvariantCultureIgnoreCase);

            if (!RegularExpression.IsRegExMatch(urlBlacklist, source, out var matchedPattern) || isAbsoluteUri || isSafeUrl)
            {
                if (isAbsoluteUri)
                    _logger?.Info("The url '{source}' has been allowed because it start with the absolute uri '{absoluteUri}'", source, absoluteUri);
                else if (isSafeUrl)
                    _logger?.Info("The url '{source}' has been allowed because it is on the safe url list", source);
                else
                    _logger?.Info("The url '{source}' has been allowed because it did not match anything on the url blacklist", source);
            }
            else
            {
                _logger?.Warn("The url '{source}' has been blocked by url blacklist pattern '{pattern}'", source, matchedPattern);
                continue;
            }

            var extension = Path.GetExtension(FileManager.RemoveInvalidFileNameChars(source));
            var fileName = GetTempFile(extension);

            try
            {
                // The local width and height attributes always go before css width and height
                var width = htmlImage.DisplayWidth;
                var height = htmlImage.DisplayHeight;
                _logger?.Info("Image width '{width}' and height '{height}' set on img tag", width, height);

                if (rotate)
                {
                    image = await GetImageAsync(htmlImage.Source, localDirectory, cancellationToken).ConfigureAwait(false);

                    if (image == null) continue;

                    try
                    {
                        if (RotateImageByExifOrientationData(image))
                        {
                            await image.WriteAsync(fileName, cancellationToken).ConfigureAwait(false);
                            _logger?.Info("Image rotated and saved to location '{path}'", fileName);
                            htmlImage.DisplayWidth = (int)image.Width;
                            htmlImage.DisplayHeight = (int)image.Height;
                            htmlImage.SetStyle(string.Empty);
                            var newSrc = new Uri(fileName).ToString();
                            _logger?.Info("Adding url '{url}' to the safe url list", newSrc);
                            safeUrls.Add(newSrc);
                            htmlImage.Source = newSrc;
                            htmlChanged = true;
                            imageChanged = true;
                        }
                    }
                    catch (Exception exception)
                    {
                        _logger?.Error(exception, "Could not auto rotate image according to the exif information");
                    }

                    if ((int)image.Width > width)
                        _logger?.Info("The image width '{width}' is greater than the original width '{originalWidth}', ignoring the image width and using the original width that is set on the img tag", image.Width, width);
                    else
                        width = (int)image.Width;

                    if ((int)image.Height > height)
                        _logger?.Info("The image height '{height}' is greater than the original height '{originalHeight}', ignoring the image height and using the original height that is set on the img tag", image.Height, height);
                    else
                        height = (int)image.Height;
                }

                if (resize)
                {
                    if (height == 0 && width == 0)
                    {
                        _logger?.Info("Could not read image dimensions from the html img tag, trying to get it from the img style attribute", width, height);
                        ICssStyleDeclaration? style = null;

                        try
                        {
                            if (context.Current != null) style = context.Current.GetComputedStyle(htmlImage);
                        }
                        catch (Exception exception)
                        {
                            _logger?.Error(exception, "Could not get computed style from html image, exception: '{error}'", exception.Message);
                        }

                        if (style != null)
                        {
                            width = ParseValue(style.GetPropertyValue("width"));
                            height = ParseValue(style.GetPropertyValue("height"));
                            _logger?.Info("Computed style from img tag to width '{width}' and height '{height}'", width, height);
                        }
                    }

                    // If we don't know the image size then get if from the image itself
                    if (width <= 0 || height <= 0)
                    {
                        _logger?.Info("Could not read image dimensions from the html img tag, getting it from the image itself", width, height);
                        image ??= await GetImageAsync(htmlImage.Source, localDirectory, cancellationToken).ConfigureAwait(false);
                        if (image == null) continue;
                        width = (int)image.Width;
                        height = (int)image.Height;
                        _logger?.Info("Got width '{width}' and height '{height}' from image", width, height);
                    }

                    if (width > maxWidth || height > maxHeight)
                    {
                        // If we did not load the image already then load it

                        image ??= await GetImageAsync(htmlImage.Source, localDirectory, cancellationToken).ConfigureAwait(false);
                        if (image == null) continue;

                        var ratio = maxWidth / (int)image.Width;

                        _logger?.Info("Rescaling image with current width '{width}', height '{height}' and ratio '{ratio}'", image.Width, image.Height, ratio);

                        var newWidth = (int)((int)image.Width * ratio);
                        if (newWidth == 0) newWidth = 1;
                        var newHeight = (int)((int)image.Height * ratio);
                        if (newHeight == 0) newHeight = 1;

                        _logger?.Info("Image rescaled to new width '{width}' and height '{height}'", newWidth, newHeight);
                        htmlImage.DisplayWidth = newWidth;
                        htmlImage.DisplayHeight = newHeight;
                        htmlImage.SetStyle(string.Empty);
                        htmlChanged = true;
                    }
                }
            }
            finally
            {
                image?.Dispose();
            }

            if (!imageChanged)
                unchangedImages.Add(htmlImage);
        }

        if (!htmlChanged)
            return new ValidateImagesResult(false, inputUri);

        foreach (var unchangedImage in unchangedImages)
        {
            using var image = await GetImageAsync(unchangedImage.Source!, localDirectory, cancellationToken).ConfigureAwait(false);

            if (image == null)
            {
                _logger?.Warn("Could not load unchanged image from location '{location}'", unchangedImage.Source);
                continue;
            }

            var extension = Path.GetExtension(unchangedImage.Source!.Contains("?")
                ? unchangedImage.Source.Split('?')[0]
                : unchangedImage.Source);
            var fileName = GetTempFile(extension);

            try
            {
                await image.WriteAsync(fileName, cancellationToken).ConfigureAwait(false);
                var newSrc = new Uri(fileName).ToString();
                safeUrls.Add(newSrc);
                unchangedImage.Source = newSrc;
                _logger?.Info("Unchanged image saved to location '{path}'", fileName);
            }
            catch (Exception exception)
            {
                _logger?.Error(exception, "Could not write unchanged image because of an exception: {exception}", ExceptionHelpers.GetInnerException(exception));
            }
        }

        var outputFile = GetTempFile(".htm");
        var outputUri = new ConvertUri(outputFile, inputUri.Encoding);
        safeUrls.Add(outputUri.ToString());

        try
        {
            _logger?.Info("Writing changed webpage to '{path}'", outputFile);

#if (NETSTANDARD2_0)
            using var fileStream = new FileStream(outputFile, FileMode.CreateNew, FileAccess.Write);
#else
            await using var fileStream = new FileStream(outputFile, FileMode.CreateNew, FileAccess.Write);
#endif

            if (inputUri.Encoding != null)
            {
#if (NETSTANDARD2_0)
                using var textWriter = new StreamWriter(fileStream, inputUri.Encoding);
#else
                await using var textWriter = new StreamWriter(fileStream, inputUri.Encoding);
#endif
                document.ToHtml(textWriter, new HtmlMarkupFormatter());
            }
            else
            {
#if (NETSTANDARD2_0)
                using var textWriter = new StreamWriter(fileStream);
#else
                await using var textWriter = new StreamWriter(fileStream);
#endif
                document.ToHtml(textWriter, new HtmlMarkupFormatter());
            }

            _logger?.Info("Changed webpage written");

            return new ValidateImagesResult(true, outputUri);
        }
        catch (Exception exception)
        {
            _logger?.Error(exception, "Could not write new html file '{path}', error: {exception}", outputFile, ExceptionHelpers.GetInnerException(exception));
            return new ValidateImagesResult(false, inputUri);
        }
    }
    #endregion

    #region GetImageAsync
    /// <summary>
    ///     Returns the <see cref="IMagickImage{TQuantumType}" /> for the given <paramref name="imageSource" />
    /// </summary>
    /// <param name="imageSource"></param>
    /// <param name="localDirectory"></param>
    /// <param name="cancellationToken"><see cref="CancellationToken"/></param>
    /// <returns></returns>
    private async Task<IMagickImage<byte>?> GetImageAsync(string imageSource, string? localDirectory, CancellationToken cancellationToken)
    {
        if (imageSource.StartsWith("data:", StringComparison.InvariantCultureIgnoreCase))
        {
            _logger?.Info("Decoding image from base64 string");

            try
            {
                var base64Data = Regex.Match(imageSource, "data:image/(?<type>.+?),(?<data>.+)").Groups["data"].Value;
                var binaryData = Convert.FromBase64String(base64Data);

                var image = new MagickImage(binaryData);
                _logger?.Info("Image decoded");
                return image;
            }
            catch (Exception exception)
            {
                _logger?.Error(exception, "Error decoding image: {exception}", ExceptionHelpers.GetInnerException(exception));
                return null;
            }
        }

        try
        {
            _logger?.Info("Getting image from url '{url}'", imageSource);

            var imageUri = new Uri(imageSource);

            if (imageUri.IsFile)
            {
                var fileName = imageUri.LocalPath;

                if (!File.Exists(fileName) && localDirectory != null)
                    fileName = Path.Combine(localDirectory, Path.GetFileName(imageUri.LocalPath));

                if (File.Exists(fileName))
                {
#if (NETSTANDARD2_0)
                    using var fileStream = OpenFileStream(fileName);
#else
                    await using var fileStream = OpenFileStream(fileName);
#endif
                    return fileStream == null ? null : new MagickImage(fileStream);
                }
            }

            switch (imageUri.Scheme)
            {
                case "https":
                case "http":
                {
#if (NETSTANDARD2_0)
                    using var webStream = await OpenDownloadStream(imageUri, true, cancellationToken).ConfigureAwait(false);
#else
                    await using var webStream = await OpenDownloadStream(imageUri, true, cancellationToken).ConfigureAwait(false);
#endif
                    if (webStream == null)
                        return null;

                    var extension = Path.GetExtension(imageUri.AbsolutePath);
                    if (extension.ToLowerInvariant() != ".svg")
                        return new MagickImage(webStream);

                    // Magick.NET rasterizes SVG through its built-in delegate, this replaces the
                    // Windows-only System.Drawing based Svg.NET library
                    var readSettings = new MagickReadSettings { Format = MagickFormat.Svg };
                    return new MagickImage(webStream, readSettings);
                }

                case "file":
                    _logger?.Warn("Ignoring local file");
                    break;

                default:
                    _logger?.Warn("Unsupported scheme '{scheme}' to get image", imageUri.Scheme);
                    return null;
            }
        }
        catch (Exception exception)
        {
            _logger?.Error(exception, "Getting image failed with exception: '{exception}'", ExceptionHelpers.GetInnerException(exception));
        }

        return null;
    }
    #endregion

    #region RotateImageByExifOrientationData
    /// <summary>
    ///     Rotate the given image according to its Exif orientation data
    /// </summary>
    /// <param name="image">The source image</param>
    /// <returns>Returns <c>true</c> when the image is rotated</returns>
    private bool RotateImageByExifOrientationData(IMagickImage<byte> image)
    {
        var orientation = image.Orientation;

        if (orientation is Orientation.Undefined or Orientation.TopLeft)
        {
            _logger?.Info("Image has no Exif orientation data or is already correctly oriented");
            return false;
        }

        _logger?.Info("Rotating image according to Exif orientation '{orientation}'", orientation);

        // AutoOrient rotates/flips the image based on the Exif orientation and resets
        // the orientation tag to TopLeft
        image.AutoOrient();
        return true;
    }
    #endregion

    #region OpenFileStream
    /// <summary>
    ///     Open the file to the given <paramref name="fileName" /> and returns it as a stream
    /// </summary>
    /// <param name="fileName"></param>
    /// <returns></returns>
    private Stream? OpenFileStream(string fileName)
    {
        try
        {
            _logger?.Info("Opening stream to file '{path}'", fileName);
            var result = File.OpenRead(fileName);
            return result;
        }
        catch (Exception exception)
        {
            _logger?.Error(exception, "Opening stream failed with exception: '{exception}'", ExceptionHelpers.GetInnerException(exception));
            return null;
        }
    }
    #endregion

    #region OpenDownloadStream
    /// <summary>
    ///     Opens a download stream to the given <paramref name="sourceUri" />
    /// </summary>
    /// <param name="sourceUri"></param>
    /// <param name="checkTimeout"></param>
    /// <param name="cancellationToken"><see cref="CancellationToken"/></param>
    /// <returns></returns>
    private async Task<Stream?> OpenDownloadStream(Uri sourceUri, bool checkTimeout, CancellationToken cancellationToken)
    {
        try
        {
            using var client = new HttpClient(FileCacheHandler);

            if (_stopwatch != null && checkTimeout)
            {
                var timeLeft = TimeLeft;
                if (_imageLoadTimeout != 0)
                    _logger?.Info("Opening stream to url '{url}' with a timeout of {timeout} milliseconds", sourceUri, timeLeft);
                else
                    _logger?.Info("Opening stream to url '{url}'", sourceUri);

                if (timeLeft == 0)
                {
                    _logger?.Error("Image load has timed out, skipping opening stream to url '{url}'", sourceUri);
                    return null;
                }

                client.Timeout = TimeSpan.FromMilliseconds(timeLeft);
            }
            else
                _logger?.Info("Opening stream to url '{url}'", sourceUri);

            var response = await client.GetAsync(sourceUri, cancellationToken).ConfigureAwait(false);

            return await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            _logger?.Error(exception, "Opening stream failed with exception: {exception}", ExceptionHelpers.GetInnerException(exception));
            return null;
        }
    }
    #endregion

    #region GetTempFile
    /// <summary>
    ///     Returns a temporary file
    /// </summary>
    /// <param name="extension">The extension (e.g. .html)</param>
    /// <returns></returns>
    private string GetTempFile(string extension)
    {
        var tempFile = Guid.NewGuid() + extension;
        return Path.Combine(_tempDirectory?.FullName ?? Path.GetTempPath(), tempFile);
    }
    #endregion

    #region Dispose
    public void Dispose()
    {
        // Just in case
        _stopwatch?.Stop();
    }
    #endregion
}
