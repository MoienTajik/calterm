# Developing calterm

calterm is a C# console app on .NET 11 that draws with [Spectre.Console](https://spectreconsole.net) and compiles to one native binary (Native AOT). People who use it don't need .NET.

## Build

You need the [.NET 11 SDK](https://dotnet.microsoft.com/download) and a C toolchain: the Xcode command line tools on macOS (`xcode-select --install`), or Visual Studio with "Desktop development with C++" on Windows.

```bash
git clone https://github.com/MoienTajik/calterm.git
cd calterm
dotnet publish -c Release -r osx-arm64 -o dist   # or osx-x64, win-x64, win-arm64
```

On Linux, build in a container. The result needs nothing from the system, not even libc, so it runs on every distribution:

```bash
docker run --rm -v "$PWD:/src" -w /src mcr.microsoft.com/dotnet/sdk:11.0-alpine-aot sh build-linux.sh
```

The result is `dist/calterm`. To run it as `calterm` from anywhere, put it on your `PATH`:

```bash
sudo mkdir -p /usr/local/bin
sudo ln -sf "$PWD/dist/calterm" /usr/local/bin/calterm
```

## Use your own Google or Microsoft client

Calendar services know an app by its client ID. Releases have one built in. A build from source doesn't, so it needs your own before you can connect an account. You can also use your own with a release. You set it up once, and it's free.

### Google

1. In the [Google Cloud console](https://console.cloud.google.com), create a project and enable the **Google Calendar API**.
2. Set up the OAuth consent screen and add your own email as a test user.
3. Create an OAuth client of type **Desktop app**.
4. Copy its ID and secret into `~/.config/calterm/config.toml`:

   ```toml
   [google]
   client_id = "..."
   client_secret = "..."
   ```

### Microsoft

1. In the [Azure portal](https://portal.azure.com/#view/Microsoft_AAD_RegisteredApps/ApplicationsListBlade), register an app for **Any Entra ID Tenant + Personal Microsoft accounts**.
2. Add the redirect URI `http://localhost` for the platform **Public client/native**.
3. Under **API permissions**, add the delegated Microsoft Graph permissions `Calendars.ReadWrite` and `offline_access`. `User.Read` is already there.
4. Copy the application (client) ID into `~/.config/calterm/config.toml`. There is no secret:

   ```toml
   [outlook]
   client_id = "..."
   ```

## Check a change

```bash
./dist/calterm --selftest   # date and time parsing, request bodies, drawing at several sizes
./dist/calterm --demo       # the full app with sample data; changes are gone when it closes
```

Neither touches a real calendar. `--demo` works with the `event` and `account list` commands too.

## Branches and releases

`main` is the only long-lived branch. Commit to it directly or through short-lived branches, and keep it working. Releases are tags on `main`:

```bash
git tag v0.0.2
git push origin v0.0.2
```

The tag starts [`release.yml`](.github/workflows/release.yml). It builds for macOS, Linux and Windows, on x64 and arm64, installs the result with the install scripts, runs the self-check, and publishes a GitHub release with the archives and a `SHA256SUMS` file. Pull requests get the same checks without publishing. The Apple silicon build is only built there, not run, so run it on a Mac before you tag: `gh run download RUN_ID -n build-osx`. The version comes from the tag. A tag with a hyphen, like `v0.0.2-rc.1`, becomes a pre-release.

Published releases are immutable: their files and tag can't be changed, and a tag name can't be used again. If a release is bad, publish a new version. To check a download against GitHub's signed record of the release:

```bash
gh release verify-asset v0.0.3 calterm-osx-arm64.tar.gz
```

The build puts the Google and Outlook clients into the binary from the repository secrets `CALTERM_GOOGLE_CLIENT_ID`, `CALTERM_GOOGLE_CLIENT_SECRET` and `CALTERM_OUTLOOK_CLIENT_ID`. That keeps them out of the source, but anyone with the binary can read them. Google and Microsoft expect this for desktop apps, so never add a secret here that has to stay private.

## Where things are

| File | |
|---|---|
| `App/App.cs` | state, main loop, sync, and the keys that move around the calendar |
| `App/App.*.cs` | one file per screen, plus the event form, the commands (`Cli`) and the self-check |
| `App/Parse.cs` | reading typed dates, times and guest lists |
| `Calendars/Provider.cs` | what a calendar service has to offer, and how services differ |
| `Calendars/Google.cs`, `Outlook.cs` | everything that is specific to one service |
| `Calendars/ICalendars.cs`, `DemoCalendars.cs` | what the app talks to: real accounts, or samples for `--demo` |
| `Calendars/OAuth.cs`, `Loopback.cs`, `Rest.cs`, `EventChanges.cs` | sign-in, HTTP and edits, shared by all services |
| `Data/` | events, accounts, settings file, stored sign-ins |
| `Ui/` | colours, the character grid that screens draw into, opening the browser |

Code outside `Google.cs` and `Outlook.cs` never checks which service an account uses. If the app has to act differently for one, add a member to `Provider`, such as `AlwaysEmailsGuests`, and ask that. To add a service, derive from `Provider` and list it in `Provider.All`.

## Good to know

- Settings are in `~/.config/calterm/config.toml` and accounts in `accounts.json` next to it. Sign-ins are in the macOS Keychain, or in `tokens` next to it on Windows (encrypted) and Linux (readable only by you).
- The install scripts are `docs/install.sh` and `docs/install.ps1`. They are live as soon as they are on `main`, and download the latest release by file name, so keep the names of the archives. The Linux binary includes OpenSSL: a security fix there needs a new release.
- Client IDs can also come from `CALTERM_GOOGLE_CLIENT_ID`, `CALTERM_GOOGLE_CLIENT_SECRET` and `CALTERM_OUTLOOK_CLIENT_ID`.
- Outlook has been tested with a personal Microsoft account: signing in, and listing, adding, editing and deleting single and repeating events. The same works with a work account, and so do inviting guests and Teams calls. Personal accounts have no Teams calls. Replying to an invitation has been tested on Google and on a personal Outlook account. Outlook takes an event off the calendar when you decline it.
- `calterm update` runs the install script from the website. Set `CALTERM_DOWNLOAD` to try it with other archives. Builds from source don't look for updates.
- Known shortcuts in the code are marked with a `ponytail:` comment that says what to do when they start to matter.
