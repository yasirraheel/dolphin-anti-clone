# Hostinger Deployment Guide (`antidetect.previewforge.online`)

Zero Composer / Node / VPS required — pure **PHP 8+ & MySQL** for Shared Hosting.

## 1. Import Database Schema
1. Open Hostinger hPanel → **Databases → phpMyAdmin** → select `u181781564_antidetect`.
2. Click **Import** → choose [`schema.sql`](schema.sql) → click **Go**.

## 2. Upload Files
Upload everything inside `server/` to the subdomain root folder (`public_html/antidetect` or the document root of `antidetect.previewforge.online`):
- `.htaccess`
- `api.php`
- `lib/db.php`, `lib/auth.php`, `lib/totp.php`
- `updates/manifest.json`

## 3. Create `config.php`
Rename or copy `config.example.php` → `config.php` on Hostinger and enter your MySQL password:
```php
'db_pass' => 'YOUR_MYSQL_PASSWORD',
```
*(Do **NOT** commit `config.php` to Git!)*

## 4. Verify API
Open in browser:
```text
https://antidetect.previewforge.online/api/health
```
You should see:
```json
{ "ok": true, "service": "AntiDetect", "time": "..." }
```
