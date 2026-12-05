//
// MhtmlExtractor.cs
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
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using AngleSharp.Html;
using AngleSharp.Html.Parser;
using Logger = ChromiumHtmlToPdfLib.Loggers.Logger;
// ReSharper disable CanSimplifyDictionaryTryGetValueWithGetValueOrDefault
// ReSharper disable CanSimplifyDictionaryLookupWithTryAdd

namespace ChromiumHtmlToPdfLib.Helpers;

/// <summary>
///     Extracts browser-generated multipart MHTML archives without a MIME dependency.
/// </summary>
internal static class MhtmlExtractor
{
    #region Fields
    /// <summary>
    ///     Maps bytes to characters without losing their original values.
    /// </summary>
    private static readonly Encoding ByteEncoding = Encoding.GetEncoding(28591);

    /// <summary>
    ///     UTF-8 encoding that rejects invalid byte sequences.
    /// </summary>
    private static readonly Encoding StrictUtf8 = new UTF8Encoding(false, true);

    /// <summary>
    ///     Matches MIME header parameters.
    /// </summary>
    private static readonly Regex Parameters = new(@";\s*(?<name>[^=;\s]+)\s*=\s*(?:""(?<value>(?:\\.|[^""\\])*)""|(?<value>[^;\s]*))", RegexOptions.CultureInvariant);

    /// <summary>
    ///     Matches CSS URLs and quoted imports.
    /// </summary>
    private static readonly Regex CssReferences = new(@"url\(\s*(?:(?<quote>['""])(?<url>[^'""]*)\k<quote>|(?<url>[^)\s]*))\s*\)|@import\s+(?<quote>['""])(?<url>[^'""]+)\k<quote>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>
    ///     Matches a CSS charset declaration at the start of a stylesheet.
    /// </summary>
    private static readonly Regex CssCharset = new("^@charset\\s+\"(?<charset>[^\"]+)\"\\s*;", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>
    ///     Provides a base URI when the archive does not specify one.
    /// </summary>
    private static readonly Uri FallbackBase = new("https://mhtml.invalid/");
    #endregion

    #region Extract
    /// <summary>
    ///     Extracts an MHTML archive and rewrites references to its resources.
    /// </summary>
    /// <param name="inputFile">The path to the archive.</param>
    /// <param name="directory">The existing directory in which to write the extracted files.</param>
    /// <param name="logger">The logger used to report extraction progress, if available.</param>
    /// <returns>The path to the extracted main HTML document.</returns>
    /// <exception cref="InvalidDataException">The archive contains invalid or unsupported MIME data.</exception>
    internal static string Extract(string inputFile, DirectoryInfo directory, Logger? logger)
    {
        logger?.Info("Extracting MHTML archive '{inputFile}' into '{directory}'", inputFile, directory.FullName);
        var entity = ParseEntity(ByteEncoding.GetString(File.ReadAllBytes(inputFile)));
        if (!entity.Type.Equals("multipart/related", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The MHTML archive is not multipart/related.");

        var root = FindRoot(entity);
        if (root == null || !root.Type.Equals("text/html", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The MHTML archive does not contain a main HTML document.");

        var parts = Leaves(entity).ToList();
        var archiveBase = Resolve(FallbackBase, entity.Header("Content-Base"), entity.Header("Content-Location"));
        var rootBase = Resolve(archiveBase, root.Header("Content-Base"), root.Header("Content-Location"));
        var resourceBase = entity.Header("Content-Base") != null || entity.Header("Content-Location") != null ? archiveBase : rootBase;
        logger?.Info("MHTML archive contains {partCount} parts; root content location is '{rootLocation}'", parts.Count, root.Header("Content-Location"));
        var locations = new Dictionary<string, string>(StringComparer.Ordinal);
        var names = new Dictionary<Entity, string>();
        foreach (var part in parts)
        {
            var name = part == root ? "index.html" : $"resource-{names.Count}{Extension(part.Type)}";
            names.Add(part, name);
            var location = part.Header("Content-Location");
            if (location != null)
                AddLocation(locations, part == root ? rootBase : Resolve(resourceBase, part.Header("Content-Base"), location), name);
            var id = part.Header("Content-ID")?.Trim().Trim('<', '>');
            if (!string.IsNullOrEmpty(id) && Uri.TryCreate("cid:" + id, UriKind.Absolute, out var cid))
                AddLocation(locations, cid, name);
        }

        foreach (var part in parts)
        {
            var path = Path.Combine(directory.FullName, names[part]);
            logger?.Info("Extracting MHTML part: type '{contentType}', transfer encoding '{transferEncoding}', content location '{contentLocation}', content ID '{contentId}', output '{path}'",
                part.Type, part.Header("Content-Transfer-Encoding") ?? "7bit", part.Header("Content-Location"), part.Header("Content-ID"), path);
            var bytes = DecodeBody(part);
            var partBase = part == root ? rootBase : Resolve(resourceBase, part.Header("Content-Base"), part.Header("Content-Location"));
            if (part.Type.Equals("text/html", StringComparison.OrdinalIgnoreCase) || part.Type.Equals("text/css", StringComparison.OrdinalIgnoreCase))
            {
                var isHtml = part.Type.Equals("text/html", StringComparison.OrdinalIgnoreCase);
                var text = DecodeText(bytes, Parameter(part.Header("Content-Type"), "charset"), isHtml, logger);
                text = isHtml
                    ? RewriteHtml(text, partBase, locations)
                    : RewriteCss(CssCharset.Replace(text, "@charset \"utf-8\";", 1), partBase, locations);
                File.WriteAllText(path, text, new UTF8Encoding(true));
                logger?.Info("Rewrote MHTML {contentType} references and saved '{path}' as UTF-8", part.Type, path);
            }
            else
            {
                File.WriteAllBytes(path, bytes);
                logger?.Info("Saved decoded MHTML part '{path}' ({byteCount} bytes)", path, bytes.Length);
            }
        }
        var rootPath = Path.Combine(directory.FullName, names[root]);
        logger?.Info("MHTML extraction completed; main HTML document is '{path}'", rootPath);
        return rootPath;
    }
    #endregion

    #region DecodeText
    /// <summary>
    ///     Decodes HTML or CSS bytes using the MIME charset, BOM, content declaration, or a fallback encoding.
    /// </summary>
    /// <param name="bytes">The decoded MIME body bytes.</param>
    /// <param name="mimeCharset">The charset declared in the MIME content type, if any.</param>
    /// <param name="isHtml">Whether the content is HTML rather than CSS.</param>
    /// <param name="logger">The logger used to report the selected encoding, if available.</param>
    /// <returns>The decoded text without a leading byte-order mark.</returns>
    /// <exception cref="InvalidDataException">A declared charset is unsupported or the text bytes are invalid for it.</exception>
    private static string DecodeText(byte[] bytes, string? mimeCharset, bool isHtml, Logger? logger)
    {
        Encoding? encoding = null;
        string? encodingSource = null;
        if (!string.IsNullOrWhiteSpace(mimeCharset))
        {
            encoding = GetEncoding(mimeCharset);
            if (encoding == null)
                throw new InvalidDataException($"Unsupported MHTML charset '{mimeCharset}'.");
            encodingSource = "MIME charset";
        }

        if (encoding == null)
        {
            encoding = DetectBom(bytes);
            if (encoding != null)
                encodingSource = "byte-order mark";
        }
        if (encoding == null)
        {
            var sample = ByteEncoding.GetString(bytes, 0, Math.Min(bytes.Length, 1024));
            var declaredCharset = isHtml ? HtmlCharset(sample) : CssCharset.Match(sample).Groups["charset"].Value;
            if (!string.IsNullOrWhiteSpace(declaredCharset))
            {
                encoding = GetEncoding(declaredCharset);
                if (encoding == null)
                    throw new InvalidDataException(
                        $"Unsupported {(isHtml ? "HTML" : "CSS")} charset '{declaredCharset}'.");

                if (isHtml && encoding.CodePage is 1200 or 1201)
                {
                    logger?.Info("HTML charset '{charset}' maps to UTF-8 for HTML encoding detection", declaredCharset);
                    encoding = Encoding.UTF8;
                }
                encodingSource = isHtml ? "HTML meta charset" : "CSS charset";
            }
        }

        if (encoding != null)
        {
            logger?.Info("Decoding MHTML text using encoding '{encoding}' from {source}", encoding.WebName, encodingSource);
            var strictEncoding = (Encoding)encoding.Clone();
            strictEncoding.DecoderFallback = DecoderFallback.ExceptionFallback;
            try { return strictEncoding.GetString(bytes).TrimStart('\ufeff'); }
            catch (DecoderFallbackException exception)
            {
                throw new InvalidDataException($"Invalid text data for MHTML encoding '{encoding.WebName}'.", exception);
            }
        }

        try
        {
            var text = StrictUtf8.GetString(bytes);
            logger?.Info("No MHTML text charset found; decoded using UTF-8");
            return text;
        }
        catch (DecoderFallbackException)
        {
            logger?.Warn("No MHTML text charset found and UTF-8 decoding failed; falling back to ISO-8859-1");
            return ByteEncoding.GetString(bytes);
        }
    }
    #endregion

    #region GetEncoding
    /// <summary>
    ///     Looks up a charset using the available encoding providers.
    /// </summary>
    /// <param name="charset">The charset name.</param>
    /// <returns>The corresponding encoding, or <c>null</c> if it is unsupported.</returns>
    private static Encoding? GetEncoding(string charset)
    {
        charset = charset.Trim();
        if (charset.Equals("x-user-defined", StringComparison.OrdinalIgnoreCase))
            charset = "windows-1252";
        try { return CodePagesEncodingProvider.Instance.GetEncoding(charset) ?? Encoding.GetEncoding(charset); }
        catch (ArgumentException) { return null; }
        catch (NotSupportedException) { return null; }
    }
    #endregion

    #region DetectBom
    /// <summary>
    ///     Detects a Unicode encoding from a leading byte-order mark.
    /// </summary>
    /// <param name="bytes">The text bytes to inspect.</param>
    /// <returns>The detected encoding, or <c>null</c> if no supported byte-order mark is present.</returns>
    private static Encoding? DetectBom(byte[] bytes)
    {
        if (bytes.Length >= 4)
        {
            if (bytes[0] == 0xff && bytes[1] == 0xfe && bytes[2] == 0 && bytes[3] == 0) return new UTF32Encoding(false, true);
            if (bytes[0] == 0 && bytes[1] == 0 && bytes[2] == 0xfe && bytes[3] == 0xff) return new UTF32Encoding(true, true);
        }
        if (bytes is [0xef, 0xbb, 0xbf, ..]) return Encoding.UTF8;
        if (bytes.Length < 2) return null;
        if (bytes[0] == 0xff && bytes[1] == 0xfe) return Encoding.Unicode;
        if (bytes[0] == 0xfe && bytes[1] == 0xff) return Encoding.BigEndianUnicode;
        return null;
    }
    #endregion

    #region HtmlCharset
    /// <summary>
    ///     Finds a charset declared by a meta element in an HTML sample.
    /// </summary>
    /// <param name="sample">The beginning of the HTML document, mapped byte-for-byte to characters.</param>
    /// <returns>The declared charset, or <c>null</c> if none is found.</returns>
    private static string? HtmlCharset(string sample)
    {
        var document = new HtmlParser().ParseDocument(sample);
        if (document.Head == null) return null;
        foreach (var meta in document.Head.QuerySelectorAll("meta"))
        {
            var charset = meta.GetAttribute("charset");
            if (!string.IsNullOrWhiteSpace(charset)) return charset;
            if (string.Equals(meta.GetAttribute("http-equiv")?.Trim(), "content-type", StringComparison.OrdinalIgnoreCase))
            {
                charset = Parameter(meta.GetAttribute("content"), "charset");
                if (!string.IsNullOrWhiteSpace(charset)) return charset;
            }
        }
        return null;
    }
    #endregion

    #region Entity
    /// <summary>
    ///     Represents a MIME entity and its headers, body, and child entities.
    /// </summary>
    private sealed class Entity
    {
        #region Fields
        /// <summary>
        ///     The entity's MIME headers, indexed case-insensitively.
        /// </summary>
        internal readonly Dictionary<string, string> Headers = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        ///     The child entities of a multipart entity.
        /// </summary>
        internal readonly List<Entity> Children = new();

        /// <summary>
        ///     The encoded body of a leaf entity.
        /// </summary>
        internal string Body = string.Empty;
        #endregion

        #region Header
        /// <summary>
        ///     Gets a MIME header by name.
        /// </summary>
        /// <param name="name">The header name.</param>
        /// <returns>The header value, or <c>null</c> if it is absent.</returns>
        internal string? Header(string name) => Headers.TryGetValue(name, out var value) ? value : null;
        #endregion

        #region Properties
        /// <summary>
        ///     The media type without its parameters, defaulting to <c>text/plain</c>.
        /// </summary>
        internal string Type => (Header("Content-Type") ?? "text/plain").Split(';')[0].Trim();
        #endregion
    }
    #endregion

    #region ParseEntity
    /// <summary>
    ///     Parses a MIME entity and its nested multipart entities.
    /// </summary>
    /// <param name="data">The MIME data represented as byte-preserving characters.</param>
    /// <returns>The parsed entity.</returns>
    /// <exception cref="InvalidDataException">The headers or multipart boundaries are invalid.</exception>
    private static Entity ParseEntity(string data)
    {
        var entity = new Entity();
        var position = 0;
        string? lastHeader = null;
        while (position < data.Length)
        {
            var line = ReadLine(data, ref position);
            if (line.Length == 0) break;
            if ((line[0] == ' ' || line[0] == '\t') && lastHeader != null)
                entity.Headers[lastHeader] += " " + line.Trim();
            else
            {
                var colon = line.IndexOf(':');
                if (colon <= 0) throw new InvalidDataException("Invalid MIME header in MHTML archive.");
                lastHeader = line.Substring(0, colon).Trim();
                entity.Headers[lastHeader] = line.Substring(colon + 1).Trim();
            }
        }
        entity.Body = data.Substring(position);
        if (!entity.Type.StartsWith("multipart/", StringComparison.OrdinalIgnoreCase)) return entity;
        var boundary = Parameter(entity.Header("Content-Type"), "boundary");
        if (string.IsNullOrEmpty(boundary)) throw new InvalidDataException("MIME multipart boundary is missing.");
        var marker = "--" + boundary;
        var start = -1;
        var closed = false;
        position = 0;
        while (position < entity.Body.Length)
        {
            var lineStart = position;
            var line = ReadLine(entity.Body, ref position).TrimEnd(' ', '\t');
            if (line != marker && line != marker + "--") continue;
            if (start >= 0)
            {
                var end = lineStart;
                if (end > start && entity.Body[end - 1] == '\n') end--;
                if (end > start && entity.Body[end - 1] == '\r') end--;
                entity.Children.Add(ParseEntity(entity.Body.Substring(start, end - start)));
            }
            if (line == marker + "--") { closed = true; break; }
            start = position;
        }
        if (!closed || entity.Children.Count == 0) throw new InvalidDataException("Invalid or incomplete MIME multipart in MHTML archive.");
        entity.Body = string.Empty;
        return entity;
    }
    #endregion

    #region ReadLine
    /// <summary>
    ///     Reads a line from MIME data and advances past its line ending.
    /// </summary>
    /// <param name="data">The data to read.</param>
    /// <param name="position">The current position, updated to the start of the next line.</param>
    /// <returns>The line without its line ending.</returns>
    private static string ReadLine(string data, ref int position)
    {
        var start = position;
        while (position < data.Length && data[position] != '\r' && data[position] != '\n') position++;
        var result = data.Substring(start, position - start);
        if (position < data.Length && data[position] == '\r') position++;
        if (position < data.Length && data[position] == '\n') position++;
        return result;
    }
    #endregion

    #region Parameter
    /// <summary>
    ///     Retrieves a named parameter from a MIME header value.
    /// </summary>
    /// <param name="header">The header value to inspect.</param>
    /// <param name="name">The parameter name.</param>
    /// <returns>The unquoted parameter value, or <c>null</c> if absent.</returns>
    private static string? Parameter(string? header, string name)
    {
        if (header == null) return null;
        foreach (Match match in Parameters.Matches(header))
            if (match.Groups["name"].Value.Equals(name, StringComparison.OrdinalIgnoreCase))
                return Regex.Replace(match.Groups["value"].Value, @"\\(.)", "$1");
        return null;
    }
    #endregion

    #region FindRoot
    /// <summary>
    ///     Finds the root entity of a multipart archive, following related-part start parameters.
    /// </summary>
    /// <param name="entity">The entity to inspect.</param>
    /// <returns>The root entity, or <c>null</c> if no suitable root exists.</returns>
    private static Entity? FindRoot(Entity entity)
    {
        if (entity.Children.Count == 0) return entity;
        if (entity.Type.Equals("multipart/related", StringComparison.OrdinalIgnoreCase))
        {
            var start = Parameter(entity.Header("Content-Type"), "start")?.Trim().Trim('<', '>');
            var child = start == null ? entity.Children[0] : entity.Children.FirstOrDefault(c => string.Equals(c.Header("Content-ID")?.Trim().Trim('<', '>'), start, StringComparison.OrdinalIgnoreCase));
            return child == null ? null : FindRoot(child);
        }
        return entity.Children.Select(FindRoot).FirstOrDefault(c => c != null && c.Type.Equals("text/html", StringComparison.OrdinalIgnoreCase));
    }
    #endregion

    #region Leaves
    /// <summary>
    ///     Enumerates the leaf MIME entities contained in an entity.
    /// </summary>
    /// <param name="entity">The entity to traverse.</param>
    /// <returns>The leaf entities in archive order.</returns>
    private static IEnumerable<Entity> Leaves(Entity entity)
    {
        if (entity.Children.Count == 0) { yield return entity; yield break; }
        foreach (var child in entity.Children)
            foreach (var part in Leaves(child)) yield return part;
    }
    #endregion

    #region DecodeBody
    /// <summary>
    ///     Decodes a MIME entity body according to its transfer encoding.
    /// </summary>
    /// <param name="entity">The leaf entity to decode.</param>
    /// <returns>The decoded body bytes.</returns>
    /// <exception cref="InvalidDataException">The transfer encoding or encoded body is invalid or unsupported.</exception>
    private static byte[] DecodeBody(Entity entity)
    {
        var transfer = (entity.Header("Content-Transfer-Encoding") ?? "7bit").Trim();
        if (transfer.Equals("base64", StringComparison.OrdinalIgnoreCase))
        {
            try { return Convert.FromBase64String(entity.Body); }
            catch (FormatException exception) { throw new InvalidDataException("Invalid base64 MIME body.", exception); }
        }
        if (transfer.Equals("quoted-printable", StringComparison.OrdinalIgnoreCase))
        {
            using var output = new MemoryStream();
            var body = entity.Body;
            for (var i = 0; i < body.Length; i++)
            {
                if (body[i] == '=')
                {
                    if (i + 1 >= body.Length) throw new InvalidDataException("Invalid quoted-printable MIME body.");
                    if (body[i + 1] == '\n') { i++; continue; }
                    if (body[i + 1] == '\r' && i + 2 < body.Length && body[i + 2] == '\n') { i += 2; continue; }
                    if (i + 2 < body.Length && Uri.IsHexDigit(body[i + 1]) && Uri.IsHexDigit(body[i + 2]))
                    { output.WriteByte((byte)(Uri.FromHex(body[i + 1]) * 16 + Uri.FromHex(body[i + 2]))); i += 2; continue; }
                    throw new InvalidDataException("Invalid quoted-printable MIME body.");
                }
                output.WriteByte((byte)body[i]);
            }
            return output.ToArray();
        }
        if (!transfer.Equals("7bit", StringComparison.OrdinalIgnoreCase) && !transfer.Equals("8bit", StringComparison.OrdinalIgnoreCase) && !transfer.Equals("binary", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"Unsupported MIME transfer encoding '{transfer}'.");
        return ByteEncoding.GetBytes(entity.Body);
    }
    #endregion

    #region Extension
    /// <summary>
    ///     Chooses a safe file extension for a MIME media type.
    /// </summary>
    /// <param name="type">The MIME media type.</param>
    /// <returns>The corresponding extension, or <c>.bin</c> for an unknown type.</returns>
    private static string Extension(string type) => type.ToLowerInvariant() switch
    {
        "text/html" => ".html", "text/css" => ".css", "image/png" => ".png", "image/jpeg" => ".jpg",
        "image/gif" => ".gif", "image/svg+xml" => ".svg", "image/webp" => ".webp", "image/x-icon" => ".ico",
        "font/woff" or "application/font-woff" or "application/x-font-woff" => ".woff",
        "font/woff2" => ".woff2", "font/ttf" or "application/x-font-ttf" => ".ttf", "font/otf" or "application/x-font-opentype" => ".otf",
        "application/javascript" => ".js", "text/javascript" => ".js", "application/pdf" => ".pdf",
        _ => ".bin"
    };
    #endregion

    #region Resolve
    /// <summary>
    ///     Resolves MIME base and location values in order against an inherited base URI.
    /// </summary>
    /// <param name="baseUri">The inherited base URI.</param>
    /// <param name="values">The URI values to resolve in sequence.</param>
    /// <returns>The resulting absolute URI.</returns>
    /// <exception cref="InvalidDataException">A URI value cannot be resolved.</exception>
    private static Uri Resolve(Uri baseUri, params string?[] values)
    {
        foreach (var value in values)
            if (!string.IsNullOrWhiteSpace(value))
            {
                if (!Uri.TryCreate(baseUri, value, out var resolved)) throw new InvalidDataException($"Invalid MHTML content URI '{value}'.");
                baseUri = resolved;
            }
        return baseUri;
    }
    #endregion

    #region Key
    /// <summary>
    ///     Creates an escaped resource lookup key without a URI fragment.
    /// </summary>
    /// <param name="uri">The absolute resource URI.</param>
    /// <returns>The URI key without its fragment.</returns>
    private static string Key(Uri uri) => uri.GetComponents(UriComponents.AbsoluteUri & ~UriComponents.Fragment, UriFormat.UriEscaped);
    #endregion

    #region AddLocation
    /// <summary>
    ///     Adds a resource location unless it has already been registered.
    /// </summary>
    /// <param name="locations">The resource lookup table.</param>
    /// <param name="uri">The absolute resource URI.</param>
    /// <param name="name">The extracted resource file name.</param>
    private static void AddLocation(Dictionary<string, string> locations, Uri uri, string name)
    {
        var key = Key(uri);
        if (!locations.ContainsKey(key)) locations.Add(key, name);
    }
    #endregion

    #region RewriteHtml
    /// <summary>
    ///     Rewrites HTML resource references and charset declarations for the extracted files.
    /// </summary>
    /// <param name="html">The original HTML text.</param>
    /// <param name="baseUri">The original document base URI.</param>
    /// <param name="locations">The extracted resource lookup table.</param>
    /// <returns>The rewritten HTML document.</returns>
    private static string RewriteHtml(string html, Uri baseUri, Dictionary<string, string> locations)
    {
        var document = new HtmlParser().ParseDocument(html);
        var firstBase = document.QuerySelector("base[href]");
        if (firstBase != null && Uri.TryCreate(baseUri, firstBase.GetAttribute("href"), out var documentBase)) baseUri = documentBase;
        foreach (var node in document.QuerySelectorAll("base[href]")) node.RemoveAttribute("href");
        foreach (var node in document.QuerySelectorAll("*"))
        {
            foreach (var attribute in node.Attributes.ToArray())
            {
                var name = attribute.Name.ToLowerInvariant();
                var value = attribute.Value;
                value = name switch
                {
                    "style" => RewriteCss(value, baseUri, locations),
                    "src" or "href" or "poster" or "background" or "data" =>
                        RewriteReference(value, baseUri, locations),
                    _ => value
                };
                if (value != attribute.Value) node.SetAttribute(attribute.Name, value);
            }
            if (node.LocalName.Equals("style", StringComparison.OrdinalIgnoreCase)) node.TextContent = RewriteCss(node.TextContent, baseUri, locations);
            if (node.LocalName.Equals("meta", StringComparison.OrdinalIgnoreCase) && node.HasAttribute("charset")) node.SetAttribute("charset", "utf-8");
            if (node.LocalName.Equals("meta", StringComparison.OrdinalIgnoreCase) && string.Equals(node.GetAttribute("http-equiv"), "content-type", StringComparison.OrdinalIgnoreCase)) node.SetAttribute("content", "text/html; charset=utf-8");
        }
        using var writer = new StringWriter();
        document.ToHtml(writer, new HtmlMarkupFormatter());
        return writer.ToString();
    }
    #endregion

    #region RewriteCss
    /// <summary>
    ///     Rewrites CSS URL and import references to extracted resources.
    /// </summary>
    /// <param name="css">The CSS text.</param>
    /// <param name="baseUri">The original stylesheet base URI.</param>
    /// <param name="locations">The extracted resource lookup table.</param>
    /// <returns>The CSS with rewritten references.</returns>
    private static string RewriteCss(string css, Uri baseUri, Dictionary<string, string> locations) => CssReferences.Replace(css, match =>
    {
        var url = match.Groups["url"];
        return match.Value.Remove(url.Index - match.Index, url.Length).Insert(url.Index - match.Index, RewriteReference(url.Value, baseUri, locations));
    });
    #endregion

    #region RewriteReference
    /// <summary>
    ///     Resolves a resource reference to an extracted file or its original URI.
    /// </summary>
    /// <param name="reference">The original resource reference.</param>
    /// <param name="baseUri">The base URI used to resolve relative references.</param>
    /// <param name="locations">The extracted resource lookup table.</param>
    /// <returns>The rewritten reference, preserving any fragment.</returns>
    private static string RewriteReference(string reference, Uri baseUri, Dictionary<string, string> locations)
    {
        if (string.IsNullOrWhiteSpace(reference) || reference.StartsWith("#", StringComparison.Ordinal) || !Uri.TryCreate(baseUri, reference, out var uri)) return reference;
        if (locations.TryGetValue(Key(uri), out var name)) return name + uri.Fragment;
        return baseUri.Host == FallbackBase.Host || Uri.IsWellFormedUriString(reference, UriKind.Absolute) ? reference : uri.AbsoluteUri;
    }
    #endregion
}
