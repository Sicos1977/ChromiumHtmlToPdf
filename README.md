# ChromiumHtmlToPdf

[![NuGet](https://img.shields.io/nuget/v/ChromeHtmlToPdf.svg)](https://www.nuget.org/packages/ChromeHtmlToPdf)
[![NuGet downloads](https://img.shields.io/nuget/dt/ChromeHtmlToPdf.svg)](https://www.nuget.org/packages/ChromeHtmlToPdf)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue.svg)](#license)
[![Documentation](https://img.shields.io/badge/docs-GitHub%20Pages-blue)](https://sicos1977.github.io/ChromiumHtmlToPdf/)

Convert HTML, web pages and local files to PDF or PNG using a headless Google Chrome or Microsoft Edge browser. The managed C# library communicates with Chromium through the Chrome DevTools Protocol; a console application is also included. The project began as an alternative to wkHtmlToPdf.

[Features](#features) | [Requirements](#requirements) | [Installation](#installation) | [Usage](#usage) | [Command line](#command-line) | [Documentation](https://sicos1977.github.io/ChromiumHtmlToPdf/) | [API reference](https://sicos1977.github.io/ChromiumHtmlToPdf/api/ChromiumHtmlToPdfLib.html) | [Support](#support-and-contributions) | [License](#license)

## Features

- Convert URLs, local files or HTML strings to PDF or PNG, with synchronous and asynchronous APIs.
- Configure paper size, margins, orientation, backgrounds, headers and footers.
- Configure browser arguments, logging, timeouts, proxies and request headers.
- Optionally sanitize HTML and capture MHTML snapshots.
- Run the console application on Windows, Linux or macOS with a supported browser installed.

## Requirements

- Library target frameworks: **.NET Standard 2.0 and 2.1**. The consuming application must support the target selected by NuGet.
- Console application: **.NET 10** runtime for the platform-independent download; the Windows x64 download includes the runtime. Building the solution requires a compatible .NET SDK.
- Google Chrome or Microsoft Edge must be installed and accessible to the application. An explicit executable path can be passed to `Converter` when automatic discovery is unsuitable.

## Installation

Install the [ChromeHtmlToPdf](https://www.nuget.org/packages/ChromeHtmlToPdf) package:

```shell
dotnet add package ChromeHtmlToPdf
```

Or use `Install-Package ChromeHtmlToPdf` in the Visual Studio Package Manager Console. Precompiled console releases, where available, are on the [releases page](https://github.com/Sicos1977/ChromiumHtmlToPdf/releases); check each release's runtime requirements.

## Usage

### Convert a web page to PDF

```csharp
using ChromiumHtmlToPdfLib;
using ChromiumHtmlToPdfLib.Settings;

using var converter = new Converter();
var settings = new PageSettings { PrintBackground = true };
await converter.ConvertToPdfAsync(new ConvertUri("https://example.com"), "example.pdf", settings);
```

For synchronous code, call `converter.ConvertToPdf(...)` with the same first three arguments. For PNG output, use `ConvertToImageAsync` or `ConvertToImage` with a `ConvertUri` and an output file. The output directory must already exist. The library also accepts HTML strings and output streams; see the [API reference](https://sicos1977.github.io/ChromiumHtmlToPdf/api/ChromiumHtmlToPdfLib.html).

### MHTML and sanitization

Local `.mht` and `.mhtml` files are loaded directly by Chromium when `SanitizeHtml` is disabled. HTML preprocessing options such as link blacklisting, image validation, fit-to-content and pre-wrapping are skipped for these files in that case, with a warning when a logger is configured.

When `SanitizeHtml` is enabled, MHTML is extracted before conversion, including archived HTML, CSS and resources. Extraction uses the converter's temporary directory; `TempDirectory` controls its location and `DoNotDeleteTempDirectory` retains it for debugging. Extracted MHTML uses a separate full-document HtmlSanitizer policy rather than the optional `Converter.Sanitizer`: it retains document structure, inline style sheets, CSS classes and the children of unknown containers, while removing active elements and their contents. Only PNG, JPEG, GIF and WebP data URLs in image `src` attributes are retained; other `data:` URLs are removed. Sanitizer removals are logged as for ordinary HTML, and failures abort the conversion. The existing HtmlSanitizer NuGet dependency supplies this policy.

This policy cannot guarantee identical layout or eliminate every CSS-based risk: custom elements are unwrapped, SVG is removed, and unsupported inline CSS rules and properties are filtered. Link elements are retained only when their `href` resolves to an existing, non-symbolic-link file in the same directory as the extracted HTML; other links are removed and logged. Unsafe attributes are still filtered. The contents of linked files are not sanitized: in particular, linked stylesheets may contain unfiltered CSS or load external resources. A warning is logged when links are retained.

Iframes are retained with an empty `sandbox` attribute, regardless of the archive's sandbox settings. This blocks scripts, forms and top-level navigation, but can change iframe functionality. Unsafe attributes and URL schemes, including `srcdoc` and `data:` sources, are removed. Frame documents are not sanitized and can load external resources or contain unfiltered CSS; a warning is logged. Sanitize untrusted documents in an isolated environment with appropriate network restrictions, and do not enable custom JavaScript for them.

For HTML and CSS parts, the extractor uses the MIME charset first, then a Unicode BOM, then an HTML meta charset (within the first 1024 bytes) or CSS `@charset`. If none is present, it tries UTF-8 and falls back to ISO-8859-1 for invalid UTF-8. Unsupported declared charsets and invalid bytes for a declared encoding produce an error. Rewritten HTML and CSS are saved as UTF-8.

When a logger is supplied to the converter, extraction logs include the output directory, MIME part locations and output files, transfer encodings, and selected text encodings. These details may contain paths or URLs from the archive.

## Command line

For Windows x64, [download the self-contained console application](https://github.com/Sicos1977/ChromiumHtmlToPdf/releases/latest/download/ChromiumHtmlToPdfConsole-win-x64.zip). Extract the ZIP and run the executable from the extracted directory; no separate .NET runtime is required:

```shell
ChromiumHtmlToPdfConsole.exe --input https://example.com --output example.pdf --browser chrome
```

For Windows, Linux or macOS, you can instead [download the platform-independent console application](https://github.com/Sicos1977/ChromiumHtmlToPdf/releases/latest/download/ChromiumHtmlToPdfConsole.zip). Extract the ZIP and run it with the .NET 10 runtime installed:

```shell
dotnet ChromiumHtmlToPdfConsole.dll --input https://example.com --output example.pdf --browser chrome
```

Both downloads require Chrome or Edge. The ZIPs are added automatically when a release is published. Prereleases are available from the [releases page](https://github.com/Sicos1977/ChromiumHtmlToPdf/releases), but are not included in the latest stable download links.

Alternatively, build the console project with the .NET 11 SDK and run it from the repository:

```shell
dotnet run --project ChromiumHtmlToPdfConsole -- --input https://example.com --output example.pdf --browser chrome
```

The console returns 0 on success and 1 on an error. Run with `--help` for the authoritative and complete option list. The most common options are listed below.

| **Option**                       | **Description**                                                                                                                                                                                                                                                       |
|----------------------------------|-----------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------|
| `--input`                        | Required. The input content, URL, or file.                                                                                                                                                                                                                            |
| `--input-is-list`                | Indicates `--input` is a list of URLs/files. Use `--output` for the location of converted files. Use `\|` to specify an output file (e.g., `inputfile.html\|myoutputfile.pdf`). Defaults to input file name if no output file is provided. |
| `--output`                       | Required. The output file.                                                                                                                                                                                                                                           |
| `--browser`                      | Required. Selects `chrome` or `edge`. |
| `--landscape`                    | (Default: false) Sets paper orientation to landscape.                                                                                                                                                                                                               |
| `--display-headerfooter`         | (Default: false) Displays header and footer.                                                                                                                                                                                                                        |
| `--header-template`              | Specifies a custom HTML template for the header. Overrides all other --header-* options.                                                                                                                                                                            |
| `--footer-template`              | Specifies a custom HTML template for the footer. Overrides all other --footer-* options.                                                                                                                                                                            |
| `--header-left`                  | Text to print in the left corner of the header. |
| `--header-center`                | Text to print in the center of the header. |
| `--header-right`                 | Text to print in the right corner of the header. |
| `--header-font-name`             | The font name to use for the header. |
| `--header-font-size`             | The font size (in pt) to use for the header. |
| `--footer-left`                  | Text to print in the left corner of the footer. |
| `--footer-center`                | Text to print in the center of the footer. |
| `--footer-right`                 | Text to print in the right corner of the footer. |
| `--footer-font-name`             | The font name to use for the footer. |
| `--footer-font-size`             | The font size (in pt) to use for the footer. |
| `--print-background`             | (Default: false) Prints background graphics.                                                                                                                                                                                                                        |
| `--scale`                        | (Default: 1) Specifies the webpage rendering scale.                                                                                                                                                                                                                 |
| `--paper-format`                 | (Default: Letter) Specifies paper format, overriding `--paper-width` and `--paper-height`. Valid values: Letter, Legal, Tabloid, Ledger, A0-A6, FitPageToContent.                                                                                                 |
| `--paper-width`                  | (Default: 8.5) Sets paper width in inches.                                                                                                                                                                                                                          |
| `--paper-height`                 | (Default: 11) Sets paper height in inches.                                                                                                                                                                                                                          |
| `--no-margins`                   | Removes margins by enabling Chromium's `--no-margins` parameter.                                                                                                                                                                                                    |
| `--window-size`                  | (Default: HD_1366_768) Specifies window size, overriding `--window-width` and `--window-height`. Examples: SVGA, XGA, FHD, _4K_UHD. |
| `--window-width`                 | (Default: 1366) Specifies window width in pixels.                                                                                                                                                                                                                   |
| `--window-height`                | (Default: 768) Specifies window height in pixels.                                                                                                                                                                                                                   |
| `--user-agent`                   | Overrides default user-agent string for Chromium.                                                                                                                                                                                                                   |
| `--margin-top`                   | (Default: 0.4) Top margin in inches.                                                                                                                                                                                                                                |
| `--margin-bottom`                | (Default: 0.4) Bottom margin in inches.                                                                                                                                                                                                                             |
| `--margin-left`                  | (Default: 0.4) Left margin in inches.                                                                                                                                                                                                                               |
| `--margin-right`                 | (Default: 0.4) Right margin in inches.                                                                                                                                                                                                                              |
| `--pageranges`                   | Specifies pages to print (e.g., '1-5, 8, 11-13').                                                                                                                                                                                                                   |
| `--chromium-location`            | Specifies Chrome/Edge location. Defaults to executable folder or registry.                                                                                                                                                                                          |
| `--chromium-userprofile`         | Specifies location for Chromium user profile.                                                                                                                                                                                                                       |
| `--proxy-server`                 | Configures Chromium to use a custom proxy server.                                                                                                                                                                                                                   |
| `--proxy-bypass-list`            | Specifies hosts to bypass proxy. Requires `--proxy-server`. Format: `*.google.com;*foo.com;127.0.0.1:8080`.                                                                                                                                                          |
| `--proxy-pac-url`                | Specifies PAC file URL for proxy (e.g., `http://wpad/windows.pac`).                                                                                                                                                                                                  |
| `--user`                         | Runs browser under a specific user (used with `--password`).                                                                                                                                                                                                        |
| `--password`                     | Specifies password for `--user`.                                                                                                                                                                                                                                    |
| `--tempfolder`                   | Specifies folder for temporary files.                                                                                                                                                                                                                               |
| `--multi-threading`              | (Default: false) Enables multi-threading (requires `--input-is-list`).                                                                                                                                                                                              |
| `--max-concurrency-level`        | (Default: 0) Limits concurrency level for multi-threading.                                                                                                                                                                                                          |
| `--wait-for-window-status`       | Waits for `window.status` to match a string before conversion.                                                                                                                                                                                                      |
| `--wait-for-window-status-timeout`| (Default: 60000) Timeout for `--wait-for-window-status`.                                                                                                                                                                                                            |
| `--timeout`                      | Specifies timeout (ms) before aborting conversion.                                                                                                                                                                                                                  |
| `--dev-tools-active-port-timeout` | Timeout (ms) waiting for DevToolsActivePort when using `--chromium-userprofile`; defaults to 10000 independently of `--timeout`. |
| `--retries`                      | Browser startup retries (default 1; 0 disables retries). Conversion failures are not retried. |
| `--media-load-timeout`           | Specifies timeout (ms) for media load after DOM content is loaded.                                                                                                                                                                                                  |
| `--pre-wrap-file-extensions`     | Wraps files in HTML `<PRE>` tags.                                                                                                                                                                                                                                   |
| `--encoding`                     | Specifies encoding for `--input` file.                                                                                                                                                                                                                              |
| `--image-resize`                 | (Default: false) Resizes images to fit page width.                                                                                                                                                                                                                  |
| `--image-rotate`                 | (Default: false) Rotates images per EXIF data.                                                                                                                                                                                                                      |
| `--image-load-timeout`           | (Default: 30000) Timeout for downloading images.                                                                                                                                                                                                                    |
| `--sanitize-html`                | (Default: false) Removes HTML elements that could lead to XSS.                                                                                                                                                                                                     |
| `--logfile`                      | Specifies log file (wildcards: `{PID}`, `{DATE}`, `{TIME}`).                                                                                                                                                                                                        |
| `--run-javascript`               | Runs JavaScript after loading webpage but before PDF conversion.                                                                                                                                                                                                   |
| `--url-blacklist`                | Blocks specified URLs (e.g., `*.google.com;*foo.com`).                                                                                                                                                                                                              |
| `--link-blacklist`               | Makes links matching the specified patterns non-clickable before conversion. |
| `--snapshot`                     | Saves webpage snapshot as `.mhtml` alongside `.pdf`.                                                                                                                                                                                                                |
| `--log-network-traffic`          | Enables logging of network traffic.                                                                                                                                                                                                                               |
| `--disk-cache-disabled`          | (Default: false) Disables disk cache.                                                                                                                                                                                                                              |
| `--disk-cache-directory`         | Specifies directory for disk cache.                                                                                                                                                                                                                                |
| `--disk-cache-size`              | Specifies size of disk cache (MB).                                                                                                                                                                                                                                 |
| `--web-socket-timeout`           | Specifies WebSocket timeout (ms).                                                                                                                                                                                                                                 |
| `--wait-for-network-idle`        | Waits until network is idle before conversion.                                                                                                                                                                                                                      |
| `--help`                         | Displays help information.                                                                                                                                                                                                                                         |
| `--version`                      | Displays version information.                                                                                                                                                                                                                                     |
| `--no-sandbox`                   | Never use a sandbox.                                                                                                                                                                                                                                     |
| `--enable-chromium-logging`      | Enables Chromium logging to chrome_debug.log; logs are overwritten when Chromium restarts. |
| `--disable-gpu`                   | Passes --disable-gpu to Chromium. This should be useful on common server hardware.                                                                                                                                                                                                                                     |
| `--ignore-certificate-errors`                   | Passes --ignore-certificate-errors to Chromium. Useful when generating from internal web server.                                                                                                                                                                                                                                     |
| `--disable-crash-reporter`                   | Passes --disable-crash-reporter and --no-crashpad to Chromium.                                                                                                                                                                                                                                     |
| `--request-headers`              | Specifies request headers in `Header1:Value1,Header2:Value2` format. |

## Logging and deployment

Pass an `ILogger` to the `Converter` constructor for conversion logs. Built-in console and stream loggers are available in `ChromiumHtmlToPdfLib.Loggers`. Set `EnableChromiumLogging` to enable Chromium's own `chrome_debug.log`; `CHROME_LOG_FILE` can override its location. Logs can contain sensitive paths and URLs.

For IIS or a service, ensure the application identity can execute the browser and access its profile, temporary files and output directory. You can pass the browser executable path explicitly to `Converter`.

Older console releases and their runtime requirements are available on the [releases page](https://github.com/Sicos1977/ChromiumHtmlToPdf/releases). An independently maintained [Scoop manifest](https://gist.github.com/arnos-stuff/4f9b2d92d812b25d0ee8335c543cba78) is also available; verify its version and runtime requirements before use.

Use separate browser cache directories for concurrent Chromium instances: a running instance can lock its cache directory.

### Linux and containers

Ensure Chromium and its dependencies are installed in the container. See [issue #39](https://github.com/Sicos1977/ChromiumHtmlToPdf/issues/39) for additional container discussion.

The library adds `--no-sandbox` on Linux. Disabling Chromium's sandbox reduces isolation; use an appropriately isolated environment, especially for untrusted input. If shared memory is too small, consider increasing `/dev/shm` or passing `--disable-dev-shm-usage` via `converter.AddChromiumArgument(...)`.

## Build the documentation

The [documentation and API reference](https://sicos1977.github.io/ChromiumHtmlToPdf/) are generated with DocFX. To build them locally, install the .NET 11 SDK and DocFX 2.78.4:

```shell
dotnet tool install --global docfx --version 2.78.4
```

On Windows, run `Docs\metadata.bat`, `Docs\build.bat`, then `Docs\serve.bat`. Alternatively, from the `Docs` directory run `docfx metadata`, `docfx build`, and `docfx serve _site`. The start page includes this README directly. The GitHub Actions workflow deploys on pushes to `master` or manual dispatch; GitHub Pages must be configured to use GitHub Actions by a repository administrator.

## Support and contributions

Search [existing issues](https://github.com/Sicos1977/ChromiumHtmlToPdf/issues) before reporting a bug or requesting a feature. Contributions are welcome through pull requests. The project is maintained by Kees van Spelde (Sicos1977).

## License

Copyright (C) 2017-2027 Kees van Spelde (Magic-Sessions). Distributed under the MIT license:

> Permission is hereby granted, free of charge, to any person obtaining a copy of this software and associated documentation files (the "Software"), to deal in the Software without restriction, including without limitation the rights to use, copy, modify, merge, publish, distribute, sublicense, and/or sell copies of the Software, and to permit persons to whom the Software is furnished to do so, subject to the following conditions:
>
> The above copyright notice and this permission notice shall be included in all copies or substantial portions of the Software.
>
> THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.
