# N-Presence

A tiny Windows tray app for custom Discord Rich Presence.

## Setup

1. Download and extract `N-Presence.zip` from Releases.
2. Create an application in the [Discord Developer Portal](https://discord.com/developers/applications).
3. Copy the application's **Application ID**.
4. Open `N-Presence.exe` while the Discord desktop app is running.
5. Paste the Application ID, fill in the text you want, and click **Save & Start**.

The default activity is **Playing Building N-Presence**, with **C# · Windows tools** as its state. Both profile buttons are optional. For each button you want to use, enter its label and a full `https://` URL.

## Image

Upload an image in your application's Rich Presence assets. Enter its asset name in **Large image asset key** and optional hover text. Leave the image fields blank if you do not want artwork.

## Tray menu

Right-click the tray icon to stop or start the presence, edit the settings, open your configured link, or quit. Double-click it to open the settings window. The elapsed activity timer remains steady when the app reconnects or republishes its activity.

Buttons may not appear when you view your own profile. Check from another account to see what other users see.

## Build

Run `build.ps1` in Windows PowerShell. The executable and blank config are placed in `dist`.

No Discord public key or client secret is needed.
