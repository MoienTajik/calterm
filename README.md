<p align="center">
  <img src="assets/calterm.png" alt="calterm showing a month of events in the terminal" width="900">
</p>

# calterm

Google and Outlook calendars in your terminal.

- Month, week, day and agenda views
- Create, edit and delete events, including repeating events, guests and video links
- Several accounts side by side
- JSON output for scripts and AI agents
- One small native binary, with no runtime to install

> Early version. Used on macOS with Google Calendar. Outlook support is written but not yet tested with a real account.

## Install

Build it with the [.NET 11 SDK](https://dotnet.microsoft.com/download) and the Xcode command line tools:

```bash
git clone https://github.com/MoienTajik/calterm.git
cd calterm
dotnet publish -c Release -r osx-arm64 -o dist   # osx-x64 on Intel
./dist/calterm --demo                            # try it with sample data
```

The commands below assume that `dist/calterm` is on your `PATH`.

## Connect Google Calendar

calterm uses your own Google client, so you need to create one first:

1. Create a project in the [Google Cloud console](https://console.cloud.google.com) and enable the **Google Calendar API**.
2. Set up the OAuth consent screen and add yourself as a test user.
3. Create an OAuth client of type **Desktop app**.
4. Put its ID and secret in `~/.config/calterm/config.toml`:

   ```toml
   [google]
   client_id = "..."
   client_secret = "..."
   ```

5. Run `calterm account add google` and sign in.

On macOS, sign-ins are stored in the Keychain.

## Keys

| Key | Does |
|---|---|
| `m` `w` `d` `a` | month, week, day, agenda |
| `←` `↓` `↑` `→` | move |
| `t` / `g` | today / go to a date |
| `n` / `p` | next / previous |
| `enter` | open the day; in the agenda, edit the event |
| `c` / `x` | new event / delete the event (agenda) |
| `j` / `o` | join the call / open in the browser (agenda) |
| `,` | settings and accounts |
| `esc` / `q` | back / quit |

Dates and times can be typed the short way: `fri`, `24 to 26 dec`, `13-14:30`, `all day`.

## Command line

```bash
calterm event list --from today --to fri -o json
calterm event create --title "Lunch" --date fri --time 13-14
calterm event edit ID --time 14-15
calterm event delete ID
```

These commands don't ask for confirmation. On Google, guests are only emailed if you add `--notify`; Outlook always emails them, so calterm requires `--notify` there. `calterm --help` lists everything.
