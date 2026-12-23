# Privacy

Last updated: 23 December 2026

calterm runs on your computer. It has no server, analytics or ads, and its developer never receives your calendar data or your sign-in.

## What calterm accesses

When you connect an account, calterm asks for:

- **your email address**, to label the account
- **your list of calendars**, so you can choose which to show
- **your events**, to show them, and to create, change or delete them when you ask

## Where it goes

calterm talks directly from your computer to Google, or to Microsoft if you connect an Outlook account. It sends your data nowhere else. If you choose to email an event's guests, Google or Microsoft sends those emails. Outlook always emails them.

## What it keeps

- Your sign-in token is in the macOS Keychain.
- Your settings, email address and calendar names are in `~/.config/calterm`.
- Events are only held in memory while calterm is running.

calterm's use of information received from Google APIs follows the [Google API Services User Data Policy](https://developers.google.com/terms/api-services-user-data-policy), including the Limited Use requirements. Your data is not sold, used for advertising, or used to train AI models.

## Removing your data

Removing an account in calterm deletes its token and details from your computer. To also withdraw calterm's permission, remove it from your [Google Account connections](https://myaccount.google.com/connections). To remove your settings, delete `~/.config/calterm`.

## Questions

[Open an issue](https://github.com/MoienTajik/calterm/issues) on GitHub.
