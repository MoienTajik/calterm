# Developing calterm

calterm is a C# console app on .NET 11 that draws with [Spectre.Console](https://spectreconsole.net) and compiles to one native binary (Native AOT). People who use it don't need .NET.

## Build

You need the [.NET 11 SDK](https://dotnet.microsoft.com/download) and the Xcode command line tools (`xcode-select --install`).

```bash
git clone https://github.com/MoienTajik/calterm.git
cd calterm
dotnet publish -c Release -r osx-arm64 -o dist   # osx-x64 on an Intel Mac
```

The result is `dist/calterm`. To run it as `calterm` from anywhere, put it on your `PATH`:

```bash
sudo mkdir -p /usr/local/bin
sudo ln -sf "$PWD/dist/calterm" /usr/local/bin/calterm
```

## Check a change

```bash
./dist/calterm --selftest   # date and time parsing, request bodies, drawing at several sizes
./dist/calterm --demo       # the full app with sample data; changes are gone when it closes
```

Neither touches a real calendar. `--demo` works with the `event` and `account list` commands too.

## Where things are

| File | |
|---|---|
| `Program.cs` | start-up, main loop, keys, sync, the calendar and settings screens, self-check |
| `Form.cs` | creating, editing and deleting events |
| `Cli.cs` | commands and JSON output |
| `Providers.cs` | Google, Outlook and demo calendars, and sign-in |
| `Data.cs` | events, accounts, settings file, stored sign-ins |
| `Ui.cs` | colours and the character grid that screens draw into |

## Good to know

- Settings are in `~/.config/calterm/config.toml` and accounts in `accounts.json` next to it. Sign-ins are in the macOS Keychain.
- Client IDs can also come from `CALTERM_GOOGLE_CLIENT_ID`, `CALTERM_GOOGLE_CLIENT_SECRET` and `CALTERM_OUTLOOK_CLIENT_ID`.
- Outlook needs a Microsoft Entra app with the delegated permissions `User.Read` and `Calendars.ReadWrite`, and its ID as `client_id` under `[outlook]`. This is untested.
- Known shortcuts in the code are marked with a `ponytail:` comment that says what to do when they start to matter.
