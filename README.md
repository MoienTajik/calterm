<p align="center">
  <img src="docs/calterm.png" alt="calterm showing a month of events in the terminal" width="900">
</p>

# calterm

Your Google and Outlook calendars, in the terminal.

See your month, week, day or agenda, and add, change or delete events without leaving the keyboard. Connect as many accounts as you like and see them together.

## Install

On macOS and Linux:

```bash
curl -fsSL https://moien.dev/calterm/install.sh | sh
```

On Windows, in PowerShell:

```powershell
irm https://moien.dev/calterm/install.ps1 | iex
```

calterm tells you when there is a new version. To install it, run `calterm update`. Versions up to 0.0.7 can't do that yet: run the install command again once.

To uninstall, first remove each account with `calterm account remove you@example.com`, so that your sign-ins are deleted too. Then delete `~/.local/bin/calterm`, or `%LOCALAPPDATA%\Programs\calterm` on Windows, and your settings in `~/.config/calterm`.

Then have a look around with sample data. No account needed:

```bash
calterm --demo
```

## Connect your calendar

Sign in with Google or Microsoft. Your browser opens, and you choose which calendars to show:

```bash
calterm account add google
calterm account add outlook
```

With a work or school Microsoft account, your administrator may have to approve calterm first.

Run it again to add another account. Your sign-in is kept in the macOS Keychain, in an encrypted file on Windows, and in a file that only you can read on Linux.

## Use it

Start it with `calterm`. The bottom line always shows the keys that work where you are.

**Look around**

| Key | |
|---|---|
| `m` `w` `d` `a` | month, week, day or agenda |
| `←` `↓` `↑` `→` | move |
| `n` `p` | next or previous month or week |
| `t` | today |
| `g` | go to a date |
| `/` | search events, from a year ago to a year from now |
| `enter` | open the selected day in the agenda |
| `tab` | go to the calendars on the left, to show or hide them with `enter` |
| `b` | show or hide the left side |
| `r` | sync now |
| `esc` | back |
| `q` | quit |

**Work with events**

| Key | |
|---|---|
| `c` | new event |
| `enter` | edit the selected event, in the agenda |
| `x` | delete the selected event, in the agenda |
| `y` | reply to an invitation, in the agenda |
| `j` | join its video call, in the agenda |
| `o` | open it in the browser, in the agenda |

In the event form, `↓↑` moves between fields and `←→` changes a value. You can also type dates and times the way you'd say them:

| Field | Examples |
|---|---|
| Date | `fri`, `tomorrow`, `24 dec`, `24 to 26 dec` |
| Time | `13-14:30`, `1pm-2pm`, `all day` |

`enter` saves after asking once more, and `esc` backs out. If an event has guests, you choose whether to email them. Outlook always emails them.

When you reply to an invitation, the organizer is told. Events you declined are dimmed. Outlook takes them off your calendar.

**Make it yours**

Press `,` for settings: theme, default view, first day of the week, 12 or 24-hour time, week numbers, weekends, update checks and more. Your accounts are there too, where you can hide single calendars.

## Scripts and AI agents

You can also manage events with commands. Add `-o json` for output that programs can read:

```bash
calterm event list --from today --to fri -o json
calterm event create --title "Lunch" --date fri --time 13-14
calterm event edit ID --time 14-15
calterm event delete ID
calterm event list --search "lunch sam"
calterm event reply ID yes
```

`ID` comes from `event list`. These commands act right away, without asking. Guests are only emailed if you add `--notify`, which Outlook requires for events with guests. If Google and Outlook use the same address, write `google:you@example.com` or `outlook:you@example.com` to say which account you mean. See `calterm --help` for all options.

---

calterm has no server: your calendar data stays between your computer and Google or Microsoft. See the [privacy policy](https://moien.dev/calterm/privacy.html).

Want to work on calterm itself, or sign in through [your own Google or Microsoft client](DEVELOPMENT.md#use-your-own-google-or-microsoft-client)? See [DEVELOPMENT.md](DEVELOPMENT.md). calterm is open source under the [MIT license](LICENSE), and its downloads contain [other open source software](THIRD-PARTY-NOTICES.txt).
