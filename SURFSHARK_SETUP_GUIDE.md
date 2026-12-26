# Surfshark / WireGuard Per-Profile Setup Guide (ProfileVault)

This guide explains how to route **individual ProfileVault browser profiles** through different **Surfshark VPN countries** using `wireproxy` (userspace WireGuard → local SOCKS5 bridge).

- **100% Per-Profile Isolated:** Your main Windows internet, normal Google Chrome, and other profiles are **not** affected.
- **No Admin / No TAP Driver Needed:** Uses `wireproxy.exe` (`windtf/wireproxy`), stored automatically in `%LOCALAPPDATA%\ProfileVault\engine\wireproxy.exe`.
- **Auto Start / Stop:** Each profile's local bridge starts automatically when you click **Start** and shuts down cleanly when you click **Stop**, sign out, or close ProfileVault.

## Step 1 — Download `.conf` files from Surfshark
1. Log in to **https://my.surfshark.com**
2. Go to **VPN → Manual setup → Desktop or mobile → WireGuard**
3. Click **Generate a new key pair** (or select an existing saved key pair).
4. Download the **`.conf`** file for each country you want (for example: UK, US, Germany, Netherlands, Bangladesh, etc.).

## Step 2 — Add the tunnel inside ProfileVault
1. Open **ProfileVault → Proxies → `+ Add proxy`**
2. Set **Protocol** to **`Surfshark / WireGuard (.conf)`**
3. Enter a **Name** (e.g. `Surfshark UK`) and **Country** code (e.g. `GB`)
4. Click **Load .conf file** and choose the downloaded `.conf` file (or paste the `.conf` text).
5. Click **Save Proxy**.

## Step 3 — Assign to a Profile
1. Go to **All Accounts** and click **Edit** on the profile you want.
2. In **Saved Proxy**, choose your Surfshark tunnel (e.g. `Surfshark UK`).
3. Set matching **Country** (e.g. `GB`) and **Timezone** (e.g. `Europe/London`).
4. Click **Save Profile** and then **Start**.

## Verify It Works
Open the **BrowserLeaks** bookmark (`https://browserleaks.com/ip`) inside that profile:
- You should see the **Surfshark country IP** inside that profile only.
- On your main PC / normal Chrome, your real ISP IP stays unchanged.

## New PC Note
On a brand new PC, simply install `ProfileVault` and add your `.conf` files. The first time you start a WireGuard profile, `ProfileVault` automatically downloads `wireproxy.exe` (~4 MB) into `%LOCALAPPDATA%\ProfileVault\engine\`.
