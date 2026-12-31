# Contributing to Voidstrap

Thank you for contributing to Voidstrap. You can help by reporting a reproducible bug, improving a translation, correcting documentation, or submitting code. This guide explains what to include and how changes are reviewed.

By taking part you agree to follow the [Code of Conduct](CODE_OF_CONDUCT.md).

## Reporting a bug

1. Search the [existing issues](https://github.com/KloBraticc/Voidstrap/issues), including closed reports, for the same problem. If a matching report is open, add useful reproduction details there.
2. Check whether the problem still occurs in the [latest release](https://github.com/KloBraticc/Voidstrap/releases/latest).
3. Choose **Bug report** from the [issue forms](https://github.com/KloBraticc/Voidstrap/issues/new/choose).
4. Include your Voidstrap version, operating system, steps to reproduce the problem, expected result, and actual result. Describe one problem per report.
5. Attach a relevant log, screenshot, or recording when available. Remove passwords, login cookies, access tokens, private server links, and other private information first.

Voidstrap supports Windows, Linux, macOS, and Android. For Linux, include your distribution, package format, desktop session, and Roblox runtime when relevant. For macOS, include your macOS version and whether the Mac uses Intel or Apple silicon. For Android, include the app flavor (`play` or `direct`) and whether you use Shizuku, ADB, or root.

Windows logs normally live in `%LOCALAPPDATA%\Voidstrap\Logs`. Use the app's log-folder shortcut when available, especially if you chose a different installation folder. If you cannot obtain a log, explain that in the report; do not post credentials to make a report more complete.

For setup questions or help using a feature, ask in the [Voidstrap Discord server](https://discord.gg/5tJBqBH8ck). Security reports use the private process below.

## Suggesting a feature

Choose **Feature request** from the [issue forms](https://github.com/KloBraticc/Voidstrap/issues/new/choose). Explain the problem, who it affects, the behavior you want, and any workarounds you have tried. Screenshots or a short example can help.

Voidstrap does not accept features intended for cheating, exploitation, account theft, or bypassing Roblox's security. A feature request starts a discussion; it is not a promise that the feature will be implemented.

## Reporting a security problem

Do not open a public issue for security problems. Follow the [security policy](SECURITY.md) to report them privately through GitHub or Discord.

## Contributing code

### Quick start

1. [Fork the repository](https://github.com/KloBraticc/Voidstrap/fork), clone your fork and create a branch.
2. Install the [.NET 11 SDK](https://dotnet.microsoft.com/download/dotnet/11.0). Most changes need nothing else.
3. Make your change, then check it from the repository root:

   ```
   dotnet build build/Check.proj
   ```

   This one command checks the Windows app and the Linux and macOS app on any system, usually in under a minute. The pull request runs the same command, so when it passes on your computer it passes there too. The first run also downloads the submodules for you.
4. Open a pull request, say what it changes and how you tested it, and add a screenshot if it changes how something looks.

You can also start without installing anything: [open Voidstrap in a codespace](https://codespaces.new/KloBraticc/Voidstrap) and run the same command there.

### Running your change

| System | Command |
| --- | --- |
| Windows | `dotnet run --project src/Voidstrap.App` |
| Linux and macOS | `dotnet run --project src/Voidstrap.Cross` |
| Android, from the `android` folder | `./gradlew installDirectDebug` |

These builds use the same settings folder as an installed Voidstrap, but they never replace the installed app.

Rust is optional on Windows while you develop: without it the app uses slower built in helpers and cannot record clips. Linux needs [Rust](https://rustup.rs) and a C compiler. See [Building](README.md#building) for release builds and packages.

### Where things are

| Folder | What it holds |
| --- | --- |
| `src/Voidstrap.App` | The desktop app for every system |
| `src/Voidstrap.Cross` | The project that builds that app for Linux and macOS |
| `src/Voidstrap.Core`, `src/Voidstrap.Platform.*` | Shared logic and the parts for each system |
| `android` | The Android app |
| `native` | Rust and C++ helpers |
| `build/Packaging` | Installers and packages |

### Text and translations

Add new text to `src/Voidstrap.App/Resources/Strings.resx` in English. That is all you have to do: the build creates the matching `Strings` property, and other languages show the English text until it is translated. In XAML use `{resources:Loc Key_Name}`, so the text follows the language of the app.

To improve a translation, edit `Strings.<language>.resx` in the same folder. Keep placeholders such as `{0}` as they are. The check tells you when one is missing.

### Code style

* Match the style of the code around your change.
* Do not add code comments. Use clear names instead to keep the code clean, and please keep profanity out.
* Fix warnings instead of suppressing them.
* Do not use dashes in UI text or log messages to prevent them from looking ugly. Dashes may be used when necessary or when there is no better alternative.
* Use named methods for event handlers and unsubscribe them when the object is cleaned up. Stop and dispose timers the same way.
* Reuse a single static `HttpClient`, pass a `CancellationToken` to background loops, and use `await Task.Delay` instead of `Thread.Sleep`.
* Use `[LibraryImport]` for native calls, not `[DllImport]`.
* A new desktop feature must work on Linux or be hidden there with the platform visibility helpers.
* On Android, request only the permissions a feature needs, do not load code at runtime, and keep matchmaker and Roblox login code in `android/app/src/direct`.

### Using AI tools

AI is allowed here and always will be, including for new contributors. Get familiar with the codebase before changing things. Use AI to help you learn and work, then read the whole diff, understand it, and test it before sending it. You're responsible for your changes and should be able to explain what they do and why.

The same review and checks apply to everyone. Read [AGENTS.md](AGENTS.md) for more on this. [CLAUDE.md](CLAUDE.md) links to that same file.

## How the checks work

A pull request only runs the checks for the files it changes.

| Check | Runs when you change | See the same result with |
| --- | --- | --- |
| Checks | `src`, `external` | `dotnet build build/Check.proj` |
| Android | `android` | `./gradlew assembleDebug lintPlayDebug lintDirectDebug` in `android` |
| Native code | `native` | `cargo check` and `cargo test` in the folder of the crate |
| Preview | `src/Voidstrap.Desktop*` | `dotnet build build/Check.proj -p:Only=Extras` |
| Packages | `build/Packaging` | The package scripts in that folder |

Errors show up directly on the changed lines of the pull request. A check that fails for another reason, such as a network problem, can be started again with **Re-run failed jobs**, which then builds everything from scratch.

The checks are fast because they start from the last good build of `main` and only compile what changed. Every night the same checks run from scratch, save a fresh starting point, and then **Packages** builds and installs every package and runs the self test of the app on macOS. Maintainers can start any of them from the **Actions** tab.

The **Community** bot labels issues and pull requests and asks once when a report is missing details. It does not approve, merge or close pull requests, except when an account imitates the maintainer. Maintainers can add `automation: off` to leave an issue or pull request alone.

## License

By contributing, you agree that your contributions are licensed under the [GNU General Public License 3.0](LICENSE).
