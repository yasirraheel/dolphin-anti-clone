<?php

declare(strict_types=1);

require_once __DIR__ . '/lib/db.php';
require_once __DIR__ . '/lib/auth.php';
require_once __DIR__ . '/lib/totp.php';
require_once __DIR__ . '/lib/mailer.php';

header('Access-Control-Allow-Origin: *');
header('Access-Control-Allow-Headers: Content-Type, Authorization');
header('Access-Control-Allow-Methods: GET, POST, DELETE, OPTIONS');

if ($_SERVER['REQUEST_METHOD'] === 'OPTIONS') {
    http_response_code(204);
    exit;
}

$method = $_SERVER['REQUEST_METHOD'];
$uriPath = parse_url($_SERVER['REQUEST_URI'] ?? '/', PHP_URL_PATH) ?: '/';
$route = preg_replace('#^/(?:api/)?vault/(?:api/)?#', '', $uriPath);
$route = preg_replace('#^/?api/?#', '', $route ?? '');
$route = trim($route ?? '', '/');

try {
    // 1. Health check
    if ($method === 'GET' && ($route === '' || $route === 'health')) {
        db()->query('SELECT 1');
        json_response(['ok' => true, 'service' => app_config()['app_name'] ?? 'AntiDetect', 'time' => gmdate('c')]);
    }

    // 2. Public Sign Up — Step 1: Request Email OTP
    if ($method === 'POST' && $route === 'signup/request') {
        $smtp = get_smtp_settings();
        if (empty($smtp['signupEnabled'])) {
            json_response(['error' => 'Public sign up is currently disabled by the administrator.'], 403);
        }
        if ($smtp['host'] === '' || $smtp['fromEmail'] === '') {
            json_response(['error' => 'Email verification (SMTP) is not configured yet. Please contact the administrator.'], 503);
        }

        $body = json_input();
        $email = strtolower(trim((string)($body['email'] ?? '')));
        $password = (string)($body['password'] ?? '');
        $name = trim((string)($body['displayName'] ?? ''));

        if (!filter_var($email, FILTER_VALIDATE_EMAIL)) {
            json_response(['error' => 'Please enter a valid email address.'], 400);
        }
        if (strlen($password) < 6) {
            json_response(['error' => 'Password must be at least 6 characters.'], 400);
        }

        $check = db()->prepare('SELECT id FROM vault_users WHERE email = ? LIMIT 1');
        $check->execute([$email]);
        if ($check->fetch()) {
            json_response(['error' => 'An account with this email already exists. Please sign in instead.'], 409);
        }

        $otp = str_pad((string)random_int(0, 999999), 6, '0', STR_PAD_LEFT);
        $otpHash = hash('sha256', $otp);
        $passHash = password_hash($password, PASSWORD_DEFAULT);
        $expiresAt = (new DateTimeImmutable('+15 minutes'))->format('Y-m-d H:i:s');

        db()->prepare('DELETE FROM vault_email_otps WHERE email = ?')->execute([$email]);
        db()->prepare(
            'INSERT INTO vault_email_otps (email, password_hash, display_name, otp_hash, expires_at, attempts)
             VALUES (?, ?, ?, ?, ?, 0)'
        )->execute([$email, $passHash, mb_substr($name, 0, 120), $otpHash, $expiresAt]);

        $html = '<div style="font-family:Segoe UI,Arial,sans-serif;max-width:480px;margin:0 auto;padding:24px;background:#0f172a;color:#e2e8f0;border-radius:12px;">'
            . '<h2 style="margin:0 0 12px;color:#34d399;">Verify your ProfileVault account</h2>'
            . '<p style="margin:0 0 16px;font-size:14px;line-height:1.6;">Use this 6-digit verification code to complete your sign up. It expires in <strong>15 minutes</strong>.</p>'
            . '<div style="font-size:32px;font-weight:700;letter-spacing:8px;text-align:center;padding:16px;background:#1e293b;border-radius:10px;color:#ffffff;margin-bottom:16px;">' . $otp . '</div>'
            . '<p style="margin:0;font-size:12px;color:#94a3b8;">If you did not request this code, you can safely ignore this email.</p>'
            . '</div>';

        send_smtp_mail($email, 'Your ProfileVault verification code: ' . $otp, $html, $smtp);

        json_response([
            'ok' => true,
            'message' => 'A 6-digit verification code has been sent to ' . $email,
        ]);
    }

    // 2b. Public Sign Up — Step 2: Verify Email OTP & Create User on Default Plan
    if ($method === 'POST' && $route === 'signup/verify') {
        $body = json_input();
        $email = strtolower(trim((string)($body['email'] ?? '')));
        $code = trim((string)($body['code'] ?? ''));
        $device = trim((string)($body['deviceName'] ?? 'Windows Desktop'));

        if (!filter_var($email, FILTER_VALIDATE_EMAIL) || !preg_match('/^\d{6}$/', $code)) {
            json_response(['error' => 'Valid email and 6-digit OTP code are required.'], 400);
        }

        $stmt = db()->prepare(
            'SELECT * FROM vault_email_otps WHERE email = ? ORDER BY id DESC LIMIT 1'
        );
        $stmt->execute([$email]);
        $otpRow = $stmt->fetch();

        if (!$otpRow || strtotime((string)$otpRow['expires_at']) < time()) {
            json_response(['error' => 'Verification code expired. Please request a new code.'], 400);
        }

        if ((int)$otpRow['attempts'] >= 5) {
            db()->prepare('DELETE FROM vault_email_otps WHERE id = ?')->execute([(int)$otpRow['id']]);
            json_response(['error' => 'Too many invalid attempts. Please sign up again.'], 429);
        }

        if (!hash_equals((string)$otpRow['otp_hash'], hash('sha256', $code))) {
            db()->prepare('UPDATE vault_email_otps SET attempts = attempts + 1 WHERE id = ?')
                ->execute([(int)$otpRow['id']]);
            json_response(['error' => 'Invalid verification code. Please check your email and try again.'], 400);
        }

        $check = db()->prepare('SELECT id FROM vault_users WHERE email = ? LIMIT 1');
        $check->execute([$email]);
        if ($check->fetch()) {
            db()->prepare('DELETE FROM vault_email_otps WHERE email = ?')->execute([$email]);
            json_response(['error' => 'An account with this email already exists.'], 409);
        }

        // Look up the default signup plan configured by Admin
        $plan = db()->query('SELECT * FROM vault_plans WHERE is_default_signup = 1 ORDER BY id ASC LIMIT 1')->fetch();
        if (!$plan) {
            $plan = db()->query('SELECT * FROM vault_plans ORDER BY max_profiles ASC, id ASC LIMIT 1')->fetch();
        }
        $planId = $plan ? (int)$plan['id'] : null;
        $planName = $plan ? (string)$plan['name'] : 'Free';
        $maxProfiles = $plan ? max(1, (int)$plan['max_profiles']) : 3;
        $allowShared = $plan ? (int)$plan['allow_shared_proxies'] : 0;

        $ins = db()->prepare(
            'INSERT INTO vault_users
             (email, password_hash, display_name, role, plan, plan_id, max_profiles, allow_shared_proxies, status, email_verified)
             VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, 1)'
        );
        $ins->execute([
            $email,
            (string)$otpRow['password_hash'],
            (string)($otpRow['display_name'] ?? ''),
            'user',
            $planName,
            $planId,
            $maxProfiles,
            $allowShared,
            'active',
        ]);
        $userId = (int)db()->lastInsertId();
        db()->prepare('DELETE FROM vault_email_otps WHERE email = ?')->execute([$email]);

        $newUserStmt = db()->prepare('SELECT * FROM vault_users WHERE id = ? LIMIT 1');
        $newUserStmt->execute([$userId]);
        $newUser = $newUserStmt->fetch();

        $token = create_session_token($userId, $device);
        json_response(['token' => $token, 'user' => format_user($newUser)], 201);
    }

    // Legacy /register route delegates note
    if ($method === 'POST' && $route === 'register') {
        json_response(['error' => 'Please use email verification sign up (/api/signup/request).'], 400);
    }

    // 3. Login
    if ($method === 'POST' && $route === 'login') {
        $body = json_input();
        $email = strtolower(trim((string)($body['email'] ?? '')));
        $password = (string)($body['password'] ?? '');
        $device = trim((string)($body['deviceName'] ?? 'Windows Desktop'));

        $stmt = db()->prepare('SELECT * FROM vault_users WHERE email = ? LIMIT 1');
        $stmt->execute([$email]);
        $user = $stmt->fetch();

        if (!$user || !password_verify($password, $user['password_hash'])) {
            json_response(['error' => 'Invalid email or password.'], 401);
        }
        if (($user['status'] ?? 'active') !== 'active') {
            json_response(['error' => 'Your account has been suspended. Contact the administrator.'], 403);
        }

        if ((bool)$user['totp_enabled'] && !empty($user['totp_secret'])) {
            $challenge = create_pending_2fa((int)$user['id']);
            json_response([
                'requires2fa' => true,
                'challengeToken' => $challenge,
            ]);
        }

        $token = create_session_token((int)$user['id'], $device);
        json_response(['token' => $token, 'user' => format_user($user)]);
    }

    // 4. Verify 2FA during login
    if ($method === 'POST' && $route === '2fa/verify-login') {
        $body = json_input();
        $challenge = trim((string)($body['challengeToken'] ?? ''));
        $code = trim((string)($body['code'] ?? ''));
        $device = trim((string)($body['deviceName'] ?? 'Windows Desktop'));

        if ($challenge === '' || $code === '') {
            json_response(['error' => 'Challenge token and 6-digit code are required.'], 400);
        }

        $hash = hash('sha256', $challenge);
        $stmt = db()->prepare(
            'SELECT u.*, p.id AS challenge_id
             FROM vault_pending_2fa p
             JOIN vault_users u ON u.id = p.user_id
             WHERE p.challenge_hash = ? AND p.expires_at > NOW()
             LIMIT 1'
        );
        $stmt->execute([$hash]);
        $row = $stmt->fetch();

        if (!$row || empty($row['totp_secret'])) {
            json_response(['error' => '2FA session expired. Please sign in again.'], 401);
        }

        if (!Totp::verify($row['totp_secret'], $code)) {
            json_response(['error' => 'Invalid 2FA code.'], 401);
        }

        db()->prepare('DELETE FROM vault_pending_2fa WHERE id = ?')->execute([(int)$row['challenge_id']]);
        $token = create_session_token((int)$row['id'], $device);
        json_response(['token' => $token, 'user' => format_user($row)]);
    }

    // Authenticated routes below
    if ($method === 'GET' && $route === 'me') {
        $user = require_auth();
        json_response(['user' => format_user($user)]);
    }

    if ($method === 'POST' && $route === 'logout') {
        $token = bearer_token();
        if ($token) {
            db()->prepare('DELETE FROM vault_auth_sessions WHERE token_hash = ?')->execute([hash('sha256', $token)]);
        }
        json_response(['ok' => true]);
    }

    // 2FA Setup
    if ($method === 'POST' && $route === '2fa/setup') {
        $user = require_auth();
        $secret = Totp::generateSecret(32);
        db()->prepare('UPDATE vault_users SET totp_secret = ?, totp_enabled = 0 WHERE id = ?')
            ->execute([$secret, (int)$user['id']]);
        $issuer = app_config()['app_name'] ?? 'AntiDetect';
        json_response([
            'secret' => $secret,
            'otpAuthUri' => Totp::otpAuthUri($issuer, $user['email'], $secret),
        ]);
    }

    // 2FA Enable
    if ($method === 'POST' && $route === '2fa/enable') {
        $user = require_auth();
        $body = json_input();
        $code = trim((string)($body['code'] ?? ''));
        if (empty($user['totp_secret'])) {
            json_response(['error' => 'Run 2FA setup first.'], 400);
        }
        if (!Totp::verify($user['totp_secret'], $code)) {
            json_response(['error' => 'Invalid 6-digit authenticator code.'], 400);
        }
        db()->prepare('UPDATE vault_users SET totp_enabled = 1 WHERE id = ?')->execute([(int)$user['id']]);
        $user['totp_enabled'] = 1;
        json_response(['ok' => true, 'user' => format_user($user)]);
    }

    // 2FA Disable
    if ($method === 'POST' && $route === '2fa/disable') {
        $user = require_auth();
        $body = json_input();
        $code = trim((string)($body['code'] ?? ''));
        if ((bool)$user['totp_enabled'] && !Totp::verify((string)$user['totp_secret'], $code)) {
            json_response(['error' => 'Enter a valid 6-digit authenticator code to disable 2FA.'], 400);
        }
        db()->prepare('UPDATE vault_users SET totp_enabled = 0, totp_secret = NULL WHERE id = ?')
            ->execute([(int)$user['id']]);
        $user['totp_enabled'] = 0;
        json_response(['ok' => true, 'user' => format_user($user)]);
    }

    // Global Policies (GET = any authenticated user; POST = admin only)
    if ($method === 'GET' && $route === 'policies') {
        require_auth();
        $row = db()->query('SELECT lock_devtools, block_extensions, blocked_urls_json, allowed_urls_json, default_start_url, updated_at FROM vault_global_policies WHERE id = 1 LIMIT 1')->fetch();
        if (!$row) {
            json_response([
                'lockDevTools' => true,
                'blockExtensions' => true,
                'blockedUrls' => ['chrome://extensions', 'chrome://extensions/*'],
                'allowedUrls' => [],
                'defaultStartUrl' => '',
                'updatedAt' => gmdate('c'),
            ]);
        }
        $urls = json_decode((string)$row['blocked_urls_json'], true);
        $allowed = json_decode((string)($row['allowed_urls_json'] ?? '[]'), true);
        json_response([
            'lockDevTools' => (bool)$row['lock_devtools'],
            'blockExtensions' => (bool)$row['block_extensions'],
            'blockedUrls' => is_array($urls) ? array_values($urls) : [],
            'allowedUrls' => is_array($allowed) ? array_values($allowed) : [],
            'defaultStartUrl' => (string)($row['default_start_url'] ?? ''),
            'updatedAt' => gmdate('Y-m-d\TH:i:s\Z', strtotime((string)$row['updated_at']) ?: time()),
        ]);
    }

    if ($method === 'POST' && $route === 'admin/policies') {
        require_admin();
        $body = json_input();
        $lockDev = !empty($body['lockDevTools']) ? 1 : 0;
        $blockExt = !empty($body['blockExtensions']) ? 1 : 0;
        $defaultStartUrl = trim((string)($body['defaultStartUrl'] ?? ''));
        $urls = array_values(array_filter(array_map(
            static fn($u): string => trim((string)$u),
            (array)($body['blockedUrls'] ?? [])
        )));
        $allowed = array_values(array_filter(array_map(
            static fn($u): string => trim((string)$u),
            (array)($body['allowedUrls'] ?? [])
        )));
        $urlsJson = json_encode($urls, JSON_UNESCAPED_UNICODE);
        $allowedJson = json_encode($allowed, JSON_UNESCAPED_UNICODE);
        $stmt = db()->prepare(
            'INSERT INTO vault_global_policies (id, lock_devtools, block_extensions, blocked_urls_json, allowed_urls_json, default_start_url)
             VALUES (1, ?, ?, ?, ?, ?)
             ON DUPLICATE KEY UPDATE
               lock_devtools = VALUES(lock_devtools),
               block_extensions = VALUES(block_extensions),
               blocked_urls_json = VALUES(blocked_urls_json),
               allowed_urls_json = VALUES(allowed_urls_json),
               default_start_url = VALUES(default_start_url)'
        );
        $stmt->execute([$lockDev, $blockExt, $urlsJson, $allowedJson, $defaultStartUrl]);
        json_response([
            'ok' => true,
            'lockDevTools' => (bool)$lockDev,
            'blockExtensions' => (bool)$blockExt,
            'blockedUrls' => $urls,
            'allowedUrls' => $allowed,
            'defaultStartUrl' => $defaultStartUrl,
        ]);
    }

    // Admin: Plans CRUD
    if ($method === 'GET' && $route === 'admin/plans') {
        require_admin();
        $rows = db()->query(
            'SELECT p.*, (SELECT COUNT(*) FROM vault_users u WHERE u.plan_id = p.id) AS users_count
             FROM vault_plans p ORDER BY p.is_default_signup DESC, p.max_profiles ASC, p.id ASC'
        )->fetchAll();
        $plans = array_map(static fn(array $r): array => [
            'id' => (int)$r['id'],
            'name' => (string)$r['name'],
            'description' => (string)($r['description'] ?? ''),
            'maxProfiles' => (int)$r['max_profiles'],
            'allowSharedProxies' => (bool)$r['allow_shared_proxies'],
            'isDefaultSignup' => (bool)$r['is_default_signup'],
            'usersCount' => (int)($r['users_count'] ?? 0),
        ], $rows);
        json_response(['plans' => $plans]);
    }

    if ($method === 'POST' && $route === 'admin/plans') {
        require_admin();
        $body = json_input();
        $name = trim((string)($body['name'] ?? ''));
        $desc = trim((string)($body['description'] ?? ''));
        $maxProfiles = max(1, (int)($body['maxProfiles'] ?? 3));
        $allowShared = !empty($body['allowSharedProxies']) ? 1 : 0;
        $isDefault = !empty($body['isDefaultSignup']) ? 1 : 0;

        if ($name === '') {
            json_response(['error' => 'Plan name is required.'], 400);
        }
        if ($isDefault) {
            db()->exec('UPDATE vault_plans SET is_default_signup = 0');
        }
        $stmt = db()->prepare(
            'INSERT INTO vault_plans (name, description, max_profiles, allow_shared_proxies, is_default_signup)
             VALUES (?, ?, ?, ?, ?)'
        );
        $stmt->execute([mb_substr($name, 0, 64), mb_substr($desc, 0, 255), $maxProfiles, $allowShared, $isDefault]);
        $id = (int)db()->lastInsertId();
        json_response([
            'ok' => true,
            'plan' => [
                'id' => $id,
                'name' => $name,
                'description' => $desc,
                'maxProfiles' => $maxProfiles,
                'allowSharedProxies' => (bool)$allowShared,
                'isDefaultSignup' => (bool)$isDefault,
                'usersCount' => 0,
            ],
        ], 201);
    }

    if ($method === 'POST' && preg_match('#^admin/plans/(\d+)/update$#', $route, $m)) {
        require_admin();
        $planId = (int)$m[1];
        $body = json_input();
        $name = trim((string)($body['name'] ?? ''));
        $desc = trim((string)($body['description'] ?? ''));
        $maxProfiles = max(1, (int)($body['maxProfiles'] ?? 3));
        $allowShared = !empty($body['allowSharedProxies']) ? 1 : 0;
        $isDefault = !empty($body['isDefaultSignup']) ? 1 : 0;

        if ($name === '') {
            json_response(['error' => 'Plan name is required.'], 400);
        }
        if ($isDefault) {
            db()->exec('UPDATE vault_plans SET is_default_signup = 0');
        }
        db()->prepare(
            'UPDATE vault_plans SET name = ?, description = ?, max_profiles = ?, allow_shared_proxies = ?, is_default_signup = ? WHERE id = ?'
        )->execute([mb_substr($name, 0, 64), mb_substr($desc, 0, 255), $maxProfiles, $allowShared, $isDefault, $planId]);

        // Optionally sync plan name on users assigned to this plan
        db()->prepare('UPDATE vault_users SET plan = ? WHERE plan_id = ?')->execute([mb_substr($name, 0, 64), $planId]);
        json_response(['ok' => true]);
    }

    if ($method === 'POST' && preg_match('#^admin/plans/(\d+)/set-default$#', $route, $m)) {
        require_admin();
        $planId = (int)$m[1];
        $chk = db()->prepare('SELECT id FROM vault_plans WHERE id = ? LIMIT 1');
        $chk->execute([$planId]);
        if (!$chk->fetch()) {
            json_response(['error' => 'Plan not found.'], 404);
        }
        db()->exec('UPDATE vault_plans SET is_default_signup = 0');
        db()->prepare('UPDATE vault_plans SET is_default_signup = 1 WHERE id = ?')->execute([$planId]);
        json_response(['ok' => true]);
    }

    if ($method === 'DELETE' && preg_match('#^admin/plans/(\d+)$#', $route, $m)) {
        require_admin();
        $planId = (int)$m[1];
        $chk = db()->prepare('SELECT is_default_signup FROM vault_plans WHERE id = ? LIMIT 1');
        $chk->execute([$planId]);
        $row = $chk->fetch();
        if (!$row) {
            json_response(['error' => 'Plan not found.'], 404);
        }
        if (!empty($row['is_default_signup'])) {
            json_response(['error' => 'Cannot delete the default sign-up plan. Assign another plan as default first.'], 400);
        }
        db()->prepare('UPDATE vault_users SET plan_id = NULL WHERE plan_id = ?')->execute([$planId]);
        db()->prepare('DELETE FROM vault_plans WHERE id = ?')->execute([$planId]);
        json_response(['ok' => true]);
    }

    // Admin: SMTP Settings
    if ($method === 'GET' && $route === 'admin/smtp') {
        require_admin();
        $s = get_smtp_settings();
        json_response([
            'host' => $s['host'],
            'port' => $s['port'],
            'encryption' => $s['encryption'],
            'username' => $s['username'],
            'hasPassword' => $s['password'] !== '',
            'fromEmail' => $s['fromEmail'],
            'fromName' => $s['fromName'],
            'signupEnabled' => $s['signupEnabled'],
        ]);
    }

    if ($method === 'POST' && $route === 'admin/smtp') {
        require_admin();
        $body = json_input();
        $enc = strtolower(trim((string)($body['encryption'] ?? 'tls')));
        if (!in_array($enc, ['tls', 'ssl', 'none'], true)) $enc = 'tls';

        $pairs = [
            'smtp_host' => trim((string)($body['host'] ?? '')),
            'smtp_port' => (string)max(1, (int)($body['port'] ?? 587)),
            'smtp_encryption' => $enc,
            'smtp_user' => trim((string)($body['username'] ?? '')),
            'smtp_from_email' => trim((string)($body['fromEmail'] ?? '')),
            'smtp_from_name' => trim((string)($body['fromName'] ?? 'ProfileVault')),
            'signup_enabled' => !empty($body['signupEnabled']) ? '1' : '0',
        ];
        // Only overwrite password if admin typed a new non-empty one
        if (isset($body['password']) && (string)$body['password'] !== '') {
            $pairs['smtp_pass'] = (string)$body['password'];
        }

        $stmt = db()->prepare(
            'INSERT INTO vault_app_settings (setting_key, setting_value) VALUES (?, ?)
             ON DUPLICATE KEY UPDATE setting_value = VALUES(setting_value)'
        );
        foreach ($pairs as $k => $v) {
            $stmt->execute([$k, $v]);
        }
        json_response(['ok' => true]);
    }

    if ($method === 'POST' && $route === 'admin/smtp/test') {
        $admin = require_admin();
        $body = json_input();
        $to = trim((string)($body['toEmail'] ?? $admin['email']));
        if (!filter_var($to, FILTER_VALIDATE_EMAIL)) {
            json_response(['error' => 'Valid test email address is required.'], 400);
        }
        $html = '<div style="font-family:Segoe UI,Arial,sans-serif;padding:20px;background:#0f172a;color:#e2e8f0;border-radius:10px;">'
            . '<h3 style="margin:0 0 8px;color:#34d399;">ProfileVault SMTP Test</h3>'
            . '<p style="margin:0;font-size:14px;">Your SMTP configuration is working! Email OTP sign-up verification is ready.</p>'
            . '</div>';
        send_smtp_mail($to, 'ProfileVault SMTP Test Email', $html);
        json_response(['ok' => true, 'message' => 'Test email sent to ' . $to]);
    }

    // Admin: List Users (includes profilesUsed, plan, maxProfiles, allowSharedProxies, status, emailVerified)
    if ($method === 'GET' && $route === 'admin/users') {
        require_admin();
        $rows = db()->query(
            'SELECT u.id, u.email, u.display_name, u.role, u.totp_enabled, u.plan, u.plan_id,
                    u.max_profiles, u.allow_shared_proxies, u.status, u.email_verified, u.created_at,
                    (SELECT COUNT(*) FROM vault_profiles p WHERE p.user_id = u.id) AS profiles_used
             FROM vault_users u ORDER BY u.id ASC'
        )->fetchAll();
        $users = array_map(static fn(array $u): array => [
            'id' => (int)$u['id'],
            'email' => $u['email'],
            'displayName' => $u['display_name'] ?? '',
            'role' => $u['role'] ?? 'user',
            'totpEnabled' => (bool)$u['totp_enabled'],
            'plan' => (string)($u['plan'] ?? 'Free'),
            'planId' => isset($u['plan_id']) && $u['plan_id'] !== null ? (int)$u['plan_id'] : null,
            'maxProfiles' => ($u['role'] ?? 'user') === 'admin' ? -1 : (int)($u['max_profiles'] ?? 3),
            'allowSharedProxies' => ($u['role'] ?? 'user') === 'admin' ? true : (bool)($u['allow_shared_proxies'] ?? false),
            'status' => (string)($u['status'] ?? 'active'),
            'emailVerified' => (bool)($u['email_verified'] ?? true),
            'profilesUsed' => (int)($u['profiles_used'] ?? 0),
            'createdAt' => gmdate('Y-m-d\TH:i:s\Z', strtotime((string)$u['created_at']) ?: time()),
        ], $rows);
        json_response(['users' => $users]);
    }

    // Admin: Create User manually
    if ($method === 'POST' && $route === 'admin/users') {
        require_admin();
        $body = json_input();
        $email = strtolower(trim((string)($body['email'] ?? '')));
        $password = (string)($body['password'] ?? '');
        $name = trim((string)($body['displayName'] ?? ''));
        $role = ($body['role'] ?? 'user') === 'admin' ? 'admin' : 'user';
        $planId = !empty($body['planId']) ? (int)$body['planId'] : null;
        $planName = trim((string)($body['plan'] ?? 'Free'));
        $maxProfiles = isset($body['maxProfiles']) ? max(1, (int)$body['maxProfiles']) : 3;
        $allowShared = !empty($body['allowSharedProxies']) ? 1 : 0;

        if ($planId) {
            $pStmt = db()->prepare('SELECT * FROM vault_plans WHERE id = ? LIMIT 1');
            $pStmt->execute([$planId]);
            $pRow = $pStmt->fetch();
            if ($pRow) {
                $planName = (string)$pRow['name'];
                if (!isset($body['maxProfiles'])) $maxProfiles = max(1, (int)$pRow['max_profiles']);
                if (!isset($body['allowSharedProxies'])) $allowShared = (int)$pRow['allow_shared_proxies'];
            }
        }

        if (!filter_var($email, FILTER_VALIDATE_EMAIL)) {
            json_response(['error' => 'Valid email address is required.'], 400);
        }
        if (strlen($password) < 6) {
            json_response(['error' => 'Password must be at least 6 characters.'], 400);
        }

        $check = db()->prepare('SELECT id FROM vault_users WHERE email = ? LIMIT 1');
        $check->execute([$email]);
        if ($check->fetch()) {
            json_response(['error' => 'A user with this email already exists.'], 409);
        }

        $hash = password_hash($password, PASSWORD_DEFAULT);
        $stmt = db()->prepare(
            'INSERT INTO vault_users (email, password_hash, display_name, role, plan, plan_id, max_profiles, allow_shared_proxies, status, email_verified)
             VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, 1)'
        );
        $stmt->execute([$email, $hash, mb_substr($name, 0, 120), $role, mb_substr($planName, 0, 64), $planId, $maxProfiles, $allowShared, 'active']);
        $newId = (int)db()->lastInsertId();
        json_response(['ok' => true, 'userId' => $newId], 201);
    }

    // Admin: Update user (plan, maxProfiles, allowSharedProxies, status)
    if ($method === 'POST' && preg_match('#^admin/users/(\d+)/update$#', $route, $m)) {
        $admin = require_admin();
        $targetId = (int)$m[1];
        $body = json_input();

        $planId = array_key_exists('planId', $body) && !empty($body['planId']) ? (int)$body['planId'] : null;
        $planName = trim((string)($body['plan'] ?? 'Free'));
        $maxProfiles = max(1, (int)($body['maxProfiles'] ?? 3));
        $allowShared = !empty($body['allowSharedProxies']) ? 1 : 0;
        $status = ($body['status'] ?? 'active') === 'suspended' ? 'suspended' : 'active';

        if ($targetId === (int)$admin['id'] && $status === 'suspended') {
            json_response(['error' => 'You cannot suspend your own admin account.'], 400);
        }

        if ($planId) {
            $pStmt = db()->prepare('SELECT name FROM vault_plans WHERE id = ? LIMIT 1');
            $pStmt->execute([$planId]);
            $foundName = $pStmt->fetchColumn();
            if ($foundName !== false) {
                $planName = (string)$foundName;
            }
        }

        db()->prepare(
            'UPDATE vault_users SET plan = ?, plan_id = ?, max_profiles = ?, allow_shared_proxies = ?, status = ? WHERE id = ?'
        )->execute([mb_substr($planName, 0, 64), $planId, $maxProfiles, $allowShared, $status, $targetId]);
        json_response(['ok' => true]);
    }

    // Admin: Delete user (and their data)
    if ($method === 'DELETE' && preg_match('#^admin/users/(\d+)$#', $route, $m)) {
        $admin = require_admin();
        $targetId = (int)$m[1];
        if ($targetId === (int)$admin['id']) {
            json_response(['error' => 'You cannot delete your own admin account.'], 400);
        }
        db()->prepare('DELETE FROM vault_profile_cookies WHERE user_id = ?')->execute([$targetId]);
        db()->prepare('DELETE FROM vault_profiles WHERE user_id = ?')->execute([$targetId]);
        db()->prepare('DELETE FROM vault_proxies WHERE user_id = ?')->execute([$targetId]);
        db()->prepare('DELETE FROM vault_auth_sessions WHERE user_id = ?')->execute([$targetId]);
        db()->prepare('DELETE FROM vault_users WHERE id = ?')->execute([$targetId]);
        json_response(['ok' => true]);
    }

    // Admin: Update user's credit balance & generation cost
    if ($method === 'POST' && preg_match('#^admin/users/(\d+)/credits$#', $route, $m)) {
        require_admin();
        $targetUserId = (int)$m[1];
        $body = json_input();
        $credits = (int)($body['credits'] ?? 0);
        $genCost = max(0, (int)($body['generationCost'] ?? 10));
        db()->prepare('UPDATE vault_users SET credits = ?, generation_cost = ? WHERE id = ?')
            ->execute([$credits, $genCost, $targetUserId]);
        db()->prepare('INSERT INTO vault_credit_logs (user_id, amount, reason, status) VALUES (?, ?, ?, ?)')
            ->execute([$targetUserId, $credits, 'admin_set', 'adjusted']);
        json_response(['ok' => true, 'userId' => $targetUserId, 'credits' => $credits, 'generationCost' => $genCost]);
    }

    // Admin: Global App Settings (e.g. Flow video generation cost)
    if ($method === 'GET' && $route === 'admin/settings') {
        require_admin();
        $row = db()->query("SELECT setting_value FROM vault_app_settings WHERE setting_key = 'flow_video_cost' LIMIT 1")->fetchColumn();
        $cost = ($row !== false && is_numeric($row)) ? max(0, (int)$row) : 10;
        json_response(['flowVideoCost' => $cost]);
    }

    if ($method === 'POST' && $route === 'admin/settings') {
        require_admin();
        $body = json_input();
        $cost = max(0, (int)($body['flowVideoCost'] ?? 10));
        db()->prepare(
            "INSERT INTO vault_app_settings (setting_key, setting_value) VALUES ('flow_video_cost', ?)
             ON DUPLICATE KEY UPDATE setting_value = VALUES(setting_value)"
        )->execute([(string)$cost]);
        json_response(['ok' => true, 'flowVideoCost' => $cost]);
    }

    // Credits: Get current user's balance
    if ($method === 'GET' && $route === 'credits') {
        $user = require_auth();
        $credits = (int)($user['credits'] ?? 0);
        $globalRow = db()->query("SELECT setting_value FROM vault_app_settings WHERE setting_key = 'flow_video_cost' LIMIT 1")->fetchColumn();
        $cost = ($globalRow !== false && is_numeric($globalRow)) ? max(0, (int)$globalRow) : max(0, (int)($user['generation_cost'] ?? 10));
        json_response([
            'credits' => $credits,
            'generationCost' => $cost,
            'unlimited' => $credits === -1,
        ]);
    }

    // Credits: Reserve before generation (atomic!)
    if ($method === 'POST' && $route === 'credits/reserve') {
        $user = require_auth();
        $userId = (int)$user['id'];
        $body = json_input();
        $refKey = trim((string)($body['refKey'] ?? ''));
        $globalRow = db()->query("SELECT setting_value FROM vault_app_settings WHERE setting_key = 'flow_video_cost' LIMIT 1")->fetchColumn();
        $cost = ($globalRow !== false && is_numeric($globalRow)) ? max(0, (int)$globalRow) : max(0, (int)($user['generation_cost'] ?? 10));
        $unlimited = ((int)($user['credits'] ?? 0) === -1);

        if ($unlimited || $cost === 0) {
            db()->prepare('INSERT INTO vault_credit_logs (user_id, amount, reason, ref_key, status) VALUES (?, 0, ?, ?, ?)')
                ->execute([$userId, 'generation_unlimited', $refKey, 'committed']);
            json_response([
                'ok' => true,
                'reservationId' => (int)db()->lastInsertId(),
                'credits' => (int)($user['credits'] ?? -1),
                'generationCost' => $cost,
                'unlimited' => true,
            ]);
        }

        $upd = db()->prepare('UPDATE vault_users SET credits = credits - ? WHERE id = ? AND credits >= ?');
        $upd->execute([$cost, $userId, $cost]);
        if ($upd->rowCount() === 0) {
            json_response(['error' => 'Insufficient credits. Please contact your administrator to add credits.'], 402);
        }

        db()->prepare('INSERT INTO vault_credit_logs (user_id, amount, reason, ref_key, status) VALUES (?, ?, ?, ?, ?)')
            ->execute([$userId, -$cost, 'flow_generation', $refKey, 'reserved']);
        $resId = (int)db()->lastInsertId();
        $newBal = (int)db()->query("SELECT credits FROM vault_users WHERE id = {$userId}")->fetchColumn();

        json_response([
            'ok' => true,
            'reservationId' => $resId,
            'credits' => $newBal,
            'generationCost' => $cost,
            'unlimited' => false,
        ]);
    }

    // Credits: Refund a failed generation
    if ($method === 'POST' && $route === 'credits/refund') {
        $user = require_auth();
        $userId = (int)$user['id'];
        $body = json_input();
        $resId = (int)($body['reservationId'] ?? 0);
        if ($resId <= 0) {
            json_response(['error' => 'reservationId is required.'], 400);
        }

        $stmt = db()->prepare('SELECT * FROM vault_credit_logs WHERE id = ? AND user_id = ? AND status = "reserved" LIMIT 1');
        $stmt->execute([$resId, $userId]);
        $log = $stmt->fetch();
        if (!$log) {
            json_response(['ok' => false, 'message' => 'Nothing to refund.']);
        }

        $refundAmt = abs((int)$log['amount']);
        if ($refundAmt > 0) {
            db()->prepare('UPDATE vault_users SET credits = credits + ? WHERE id = ? AND credits >= 0')
                ->execute([$refundAmt, $userId]);
        }
        db()->prepare('UPDATE vault_credit_logs SET status = "refunded" WHERE id = ?')->execute([$resId]);
        $newBal = (int)db()->query("SELECT credits FROM vault_users WHERE id = {$userId}")->fetchColumn();
        json_response(['ok' => true, 'credits' => $newBal, 'refunded' => $refundAmt]);
    }

    // Admin: Update assigned vault_profiles for an existing user
    if ($method === 'POST' && preg_match('#^admin/users/(\d+)/profiles$#', $route, $m)) {
        require_admin();
        $targetUserId = (int)$m[1];
        $body = json_input();
        $assignedIds = array_values(array_filter(array_map('strval', (array)($body['assignedProfileIds'] ?? []))));

        db()->prepare('DELETE FROM vault_user_profiles WHERE user_id = ?')->execute([$targetUserId]);
        if ($assignedIds) {
            $ins = db()->prepare('INSERT IGNORE INTO vault_user_profiles (user_id, profile_id) VALUES (?, ?)');
            foreach ($assignedIds as $pid) {
                $ins->execute([$targetUserId, $pid]);
            }
        }
        json_response(['ok' => true, 'userId' => $targetUserId, 'assignedProfileIds' => $assignedIds]);
    }

    // Profiles: List (strictly isolated per user: every user ONLY sees their OWN profiles)
    if ($method === 'GET' && $route === 'profiles') {
        $user = require_auth();
        $stmt = db()->prepare(
            'SELECT p.*, COALESCE(c.cookie_count, 0) AS cookie_count, c.updated_at AS cookies_updated_at
             FROM vault_profiles p
             LEFT JOIN vault_profile_cookies c ON c.user_id = p.user_id AND c.profile_id = p.id
             WHERE p.user_id = ?
             ORDER BY p.created_at DESC'
        );
        $stmt->execute([(int)$user['id']]);
        $rows = $stmt->fetchAll();

        $profiles = array_map(static function (array $r): array {
            $tags = json_decode((string)($r['tags_json'] ?? '[]'), true);
            $allowedUrls = json_decode((string)($r['allowed_urls_json'] ?? '[]'), true);
            return [
                'id' => $r['id'],
                'name' => $r['name'],
                'notes' => $r['notes'] ?? '',
                'tags' => is_array($tags) ? $tags : [],
                'allowedUrls' => is_array($allowedUrls) ? array_values($allowedUrls) : [],
                'folder' => $r['folder'],
                'platform' => $r['platform'],
                'platformVersion' => $r['platform_version'],
                'browserBrand' => $r['browser_brand'],
                'cpuCores' => (int)$r['cpu_cores'],
                'seed' => (int)$r['seed'],
                'timezone' => $r['timezone'],
                'language' => $r['language'],
                'country' => $r['country'],
                'startUrl' => $r['start_url'],
                'proxyId' => $r['proxy_id'],
                'proxyOverride' => $r['proxy_override'],
                'vaultCredsEncrypted' => (string)($r['vault_creds_encrypted'] ?? ''),
                'lastLaunchedAt' => !empty($r['last_launched_at']) ? gmdate('Y-m-d\TH:i:s\Z', strtotime((string)$r['last_launched_at'])) : null,
                'createdAt' => !empty($r['created_at']) ? gmdate('Y-m-d\TH:i:s\Z', strtotime((string)$r['created_at'])) : gmdate('Y-m-d\TH:i:s\Z'),
                'cookieCount' => (int)$r['cookie_count'],
            ];
        }, $rows);

        json_response(['profiles' => $profiles]);
    }

    // Profiles: Save (upsert by id — any authenticated user for OWN profiles, enforces max_profiles quota)
    if ($method === 'POST' && $route === 'profiles/save') {
        $user = require_auth();
        $userId = (int)$user['id'];
        $isAdmin = ($user['role'] ?? 'user') === 'admin';
        $p = json_input();
        $id = trim((string)($p['id'] ?? ''));
        if ($id === '') {
            json_response(['error' => 'Profile id is required.'], 400);
        }

        // Ownership & quota check
        $existingStmt = db()->prepare('SELECT user_id FROM vault_profiles WHERE id = ? LIMIT 1');
        $existingStmt->execute([$id]);
        $existingRow = $existingStmt->fetch();
        if ($existingRow && (int)$existingRow['user_id'] !== $userId) {
            json_response(['error' => 'Forbidden: this profile belongs to another user.'], 403);
        }
        if (!$existingRow && !$isAdmin) {
            $maxProfiles = max(1, (int)($user['max_profiles'] ?? 3));
            $cntStmt = db()->prepare('SELECT COUNT(*) FROM vault_profiles WHERE user_id = ?');
            $cntStmt->execute([$userId]);
            $currentCount = (int)$cntStmt->fetchColumn();
            if ($currentCount >= $maxProfiles) {
                $planLabel = (string)($user['plan'] ?? 'Free');
                json_response([
                    'error' => "Profile limit reached ({$currentCount}/{$maxProfiles}) on your {$planLabel} plan. Contact admin to upgrade.",
                ], 403);
            }
        }
        $targetUserId = $userId;

        $tagsJson = json_encode(array_values(array_filter((array)($p['tags'] ?? []))));
        $allowedUrlsJson = json_encode(array_values(array_filter(array_map(
            static fn($u): string => trim((string)$u),
            (array)($p['allowedUrls'] ?? [])
        ))));
        $createdAt = gmdate('Y-m-d H:i:s');
        $lastLaunched = !empty($p['lastLaunchedAt'])
            ? gmdate('Y-m-d H:i:s', strtotime((string)$p['lastLaunchedAt']) ?: time())
            : null;

        $stmt = db()->prepare(
            'INSERT INTO vault_profiles
             (id, user_id, name, notes, tags_json, allowed_urls_json, folder, platform, platform_version, browser_brand,
              cpu_cores, seed, timezone, language, country, start_url, proxy_id, proxy_override,
              vault_creds_encrypted, last_launched_at, created_at)
             VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?)
             ON DUPLICATE KEY UPDATE
               name = VALUES(name),
               notes = VALUES(notes),
               tags_json = VALUES(tags_json),
               allowed_urls_json = VALUES(allowed_urls_json),
               folder = VALUES(folder),
               platform = VALUES(platform),
               platform_version = VALUES(platform_version),
               browser_brand = VALUES(browser_brand),
               cpu_cores = VALUES(cpu_cores),
               seed = VALUES(seed),
               timezone = VALUES(timezone),
               language = VALUES(language),
               country = VALUES(country),
               start_url = VALUES(start_url),
               proxy_id = VALUES(proxy_id),
               proxy_override = VALUES(proxy_override),
               vault_creds_encrypted = VALUES(vault_creds_encrypted),
               last_launched_at = VALUES(last_launched_at)'
        );
        $stmt->execute([
            $id,
            $targetUserId,
            (string)($p['name'] ?? 'Profile'),
            (string)($p['notes'] ?? ''),
            $tagsJson,
            $allowedUrlsJson,
            (string)($p['folder'] ?? 'Default'),
            (string)($p['platform'] ?? 'windows'),
            (string)($p['platformVersion'] ?? '15.0.0'),
            (string)($p['browserBrand'] ?? 'Chrome'),
            max(2, (int)($p['cpuCores'] ?? 8)),
            (int)($p['seed'] ?? random_int(10000, 999999999)),
            (string)($p['timezone'] ?? 'America/New_York'),
            (string)($p['language'] ?? 'en-US'),
            (string)($p['country'] ?? 'US'),
            (string)($p['startUrl'] ?? 'https://browserleaks.com/ip'),
            !empty($p['proxyId']) ? (string)$p['proxyId'] : null,
            (string)($p['proxyOverride'] ?? ''),
            (string)($p['vaultCredsEncrypted'] ?? ''),
            $lastLaunched,
            $createdAt,
        ]);

        json_response(['ok' => true, 'id' => $id]);
    }

    // Profiles: Delete — owner only
    if ($method === 'DELETE' && preg_match('#^profiles/([^/]+)$#', $route, $m)) {
        $user = require_auth();
        db()->prepare('DELETE FROM vault_profile_cookies WHERE user_id = ? AND profile_id = ?')
            ->execute([(int)$user['id'], $m[1]]);
        db()->prepare('DELETE FROM vault_profiles WHERE user_id = ? AND id = ?')
            ->execute([(int)$user['id'], $m[1]]);
        json_response(['ok' => true]);
    }

    // Profile Cookies: Upload (encrypted blob — owner only)
    if ($method === 'POST' && preg_match('#^profiles/([^/]+)/cookies$#', $route, $m)) {
        $user = require_auth();
        $body = json_input();
        $payload = (string)($body['encryptedPayload'] ?? '');
        $count = max(0, (int)($body['cookieCount'] ?? 0));

        if ($payload === '') {
            json_response(['error' => 'encryptedPayload is required.'], 400);
        }

        $check = db()->prepare('SELECT user_id FROM vault_profiles WHERE id = ? AND user_id = ? LIMIT 1');
        $check->execute([$m[1], (int)$user['id']]);
        if (!$check->fetch()) {
            json_response(['error' => 'Profile not found.'], 404);
        }

        $stmt = db()->prepare(
            'INSERT INTO vault_profile_cookies (user_id, profile_id, encrypted_payload, cookie_count)
             VALUES (?, ?, ?, ?)
             ON DUPLICATE KEY UPDATE
               encrypted_payload = VALUES(encrypted_payload),
               cookie_count = VALUES(cookie_count)'
        );
        $stmt->execute([(int)$user['id'], $m[1], $payload, $count]);
        json_response(['ok' => true, 'cookieCount' => $count]);
    }

    // Profile Cookies: Download (encrypted blob — owner only)
    if ($method === 'GET' && preg_match('#^profiles/([^/]+)/cookies$#', $route, $m)) {
        $user = require_auth();
        $stmt = db()->prepare(
            'SELECT encrypted_payload, cookie_count, updated_at
             FROM vault_profile_cookies
             WHERE user_id = ? AND profile_id = ?
             ORDER BY updated_at DESC LIMIT 1'
        );
        $stmt->execute([(int)$user['id'], $m[1]]);
        $row = $stmt->fetch();
        if (!$row) {
            json_response(['encryptedPayload' => null, 'cookieCount' => 0]);
        }
        json_response([
            'encryptedPayload' => $row['encrypted_payload'],
            'cookieCount' => (int)$row['cookie_count'],
            'updatedAt' => $row['updated_at'],
        ]);
    }

    // Flow Projects: List (user sees ONLY own projects; admin sees ALL users' projects)
    if ($method === 'GET' && $route === 'flow-projects') {
        $user = require_auth();
        if (($user['role'] ?? 'user') === 'admin') {
            $stmt = db()->query(
                'SELECT fp.id, fp.user_id, fp.profile_id, fp.project_key, fp.title, fp.url, fp.created_at, fp.updated_at, u.email AS owner_email
                 FROM vault_flow_projects fp
                 JOIN vault_users u ON u.id = fp.user_id
                 ORDER BY fp.updated_at DESC'
            );
        } else {
            $stmt = db()->prepare(
                'SELECT fp.id, fp.user_id, fp.profile_id, fp.project_key, fp.title, fp.url, fp.created_at, fp.updated_at, u.email AS owner_email
                 FROM vault_flow_projects fp
                 JOIN vault_users u ON u.id = fp.user_id
                 WHERE fp.user_id = ?
                 ORDER BY fp.updated_at DESC'
            );
            $stmt->execute([(int)$user['id']]);
        }
        $rows = $stmt->fetchAll();
        $projects = array_map(static fn(array $r): array => [
            'id' => (int)$r['id'],
            'userId' => (int)$r['user_id'],
            'ownerEmail' => $r['owner_email'],
            'profileId' => $r['profile_id'],
            'projectKey' => $r['project_key'],
            'title' => $r['title'],
            'url' => $r['url'],
            'createdAt' => gmdate('Y-m-d\TH:i:s\Z', strtotime((string)$r['created_at']) ?: time()),
            'updatedAt' => gmdate('Y-m-d\TH:i:s\Z', strtotime((string)$r['updated_at']) ?: time()),
        ], $rows);
        json_response(['projects' => $projects, 'role' => $user['role'] ?? 'user']);
    }

    // Flow Projects: Save / Update (bound to current logged-in user)
    if ($method === 'POST' && $route === 'flow-projects') {
        $user = require_auth();
        $body = json_input();
        $projectKey = trim((string)($body['projectKey'] ?? ''));
        $url = trim((string)($body['url'] ?? ''));
        $title = trim((string)($body['title'] ?? 'Untitled Project'));
        $profileId = !empty($body['profileId']) ? trim((string)$body['profileId']) : null;

        if ($projectKey === '' || $url === '') {
            json_response(['error' => 'projectKey and url are required.'], 400);
        }

        // Prevent another user from claiming an already-owned project key
        $ownerCheck = db()->prepare('SELECT id, user_id, title FROM vault_flow_projects WHERE project_key = ? LIMIT 1');
        $ownerCheck->execute([mb_substr($projectKey, 0, 190)]);
        $existing = $ownerCheck->fetch();
        if ($existing && (int)$existing['user_id'] !== (int)$user['id'] && ($user['role'] ?? 'user') !== 'admin') {
            json_response(['error' => 'Forbidden: project belongs to another user.'], 403);
        }

        $targetUserId = $existing ? (int)$existing['user_id'] : (int)$user['id'];
        $isGenericTitle = $title === '' || strcasecmp($title, 'auto') === 0 || strcasecmp($title, 'Untitled Project') === 0 || stripos($title, 'Flow Project ') === 0;
        if ($isGenericTitle) {
            if ($existing && !empty($existing['title'])) {
                $title = (string)$existing['title'];
            } else {
                $numStmt = db()->prepare('SELECT title FROM vault_flow_projects WHERE user_id = ?');
                $numStmt->execute([$targetUserId]);
                $maxNum = 0;
                foreach ($numStmt->fetchAll() as $row) {
                    if (preg_match('/^Project\s+(\d+)$/i', trim((string)$row['title']), $tm)) {
                        $n = (int)$tm[1];
                        if ($n > $maxNum) $maxNum = $n;
                    }
                }
                $title = 'Project ' . ($maxNum + 1);
            }
        }
        $stmt = db()->prepare(
            'INSERT INTO vault_flow_projects (user_id, profile_id, project_key, title, url)
             VALUES (?, ?, ?, ?, ?)
             ON DUPLICATE KEY UPDATE
               title = VALUES(title),
               url = VALUES(url),
               profile_id = COALESCE(VALUES(profile_id), profile_id)'
        );
        $stmt->execute([
            $targetUserId,
            $profileId,
            mb_substr($projectKey, 0, 190),
            mb_substr($title, 0, 255),
            mb_substr($url, 0, 1000),
        ]);
        json_response(['ok' => true, 'projectKey' => $projectKey, 'title' => $title]);
    }

    // Flow Projects: Delete (owner or admin only)
    if ($method === 'DELETE' && preg_match('#^flow-projects/(\d+)$#', $route, $m)) {
        $user = require_auth();
        $id = (int)$m[1];
        if (($user['role'] ?? 'user') === 'admin') {
            db()->prepare('DELETE FROM vault_flow_projects WHERE id = ?')->execute([$id]);
        } else {
            db()->prepare('DELETE FROM vault_flow_projects WHERE id = ? AND user_id = ?')->execute([$id, (int)$user['id']]);
        }
        json_response(['ok' => true]);
    }

    // ChatGPT Isolated Chats: List (user sees own chats; admin sees ALL)
    if ($method === 'GET' && $route === 'chatgpt-chats') {
        $user = require_auth();
        if (($user['role'] ?? 'user') === 'admin') {
            $stmt = db()->query(
                'SELECT c.id, c.user_id, c.profile_id, c.chat_id, c.title, c.url, c.official_share_url, c.pinned, c.created_at, c.updated_at, u.email AS owner_email
                 FROM vault_chatgpt_chats c
                 JOIN vault_users u ON u.id = c.user_id
                 ORDER BY c.pinned DESC, c.updated_at DESC'
            );
        } else {
            $stmt = db()->prepare(
                'SELECT c.id, c.user_id, c.profile_id, c.chat_id, c.title, c.url, c.official_share_url, c.pinned, c.created_at, c.updated_at, u.email AS owner_email
                 FROM vault_chatgpt_chats c
                 JOIN vault_users u ON u.id = c.user_id
                 WHERE c.user_id = ?
                 ORDER BY c.pinned DESC, c.updated_at DESC'
            );
            $stmt->execute([(int)$user['id']]);
        }
        $chats = array_map(static fn(array $r): array => [
            'id' => (int)$r['id'],
            'userId' => (int)$r['user_id'],
            'ownerEmail' => $r['owner_email'],
            'profileId' => $r['profile_id'],
            'chatId' => $r['chat_id'],
            'title' => $r['title'],
            'url' => $r['url'],
            'officialShareUrl' => $r['official_share_url'] ?: '',
            'pinned' => (bool)$r['pinned'],
            'createdAt' => gmdate('Y-m-d\TH:i:s\Z', strtotime((string)$r['created_at']) ?: time()),
            'updatedAt' => gmdate('Y-m-d\TH:i:s\Z', strtotime((string)$r['updated_at']) ?: time()),
        ], $stmt->fetchAll());
        json_response(['chats' => $chats, 'role' => $user['role'] ?? 'user']);
    }

    // ChatGPT Isolated Chats: Save / Update
    if ($method === 'POST' && $route === 'chatgpt-chats') {
        $user = require_auth();
        $body = json_input();
        $chatId = trim((string)($body['chatId'] ?? ''));
        $url = trim((string)($body['url'] ?? ''));
        $title = trim((string)($body['title'] ?? ''));
        $officialShareUrl = trim((string)($body['officialShareUrl'] ?? ''));
        $profileId = !empty($body['profileId']) ? trim((string)$body['profileId']) : null;

        if ($chatId === '' || !preg_match('/^[A-Za-z0-9_-]{8,120}$/', $chatId) || stripos($chatId, 'local-') === 0) {
            json_response(['error' => 'Valid non-temporary chatId is required.'], 400);
        }
        if ($url === '') $url = 'https://chatgpt.com/c/' . $chatId;
        if ($officialShareUrl !== '' && !preg_match('#^https://(?:chatgpt\.com|chat\.openai\.com)/share/[A-Za-z0-9_-]+#i', $officialShareUrl)) {
            $officialShareUrl = '';
        }

        $chk = db()->prepare('SELECT id, user_id, title, official_share_url FROM vault_chatgpt_chats WHERE chat_id = ? LIMIT 1');
        $chk->execute([$chatId]);
        $existing = $chk->fetch();
        if ($existing && (int)$existing['user_id'] !== (int)$user['id'] && ($user['role'] ?? 'user') !== 'admin') {
            json_response(['error' => 'Forbidden: chat belongs to another user.'], 403);
        }

        $targetUserId = $existing ? (int)$existing['user_id'] : (int)$user['id'];
        $finalTitle = ($title !== '' && strcasecmp($title, 'ChatGPT') !== 0)
            ? mb_substr($title, 0, 255)
            : ($existing && !empty($existing['title']) ? (string)$existing['title'] : 'New Chat');
        $finalShare = $officialShareUrl !== ''
            ? mb_substr($officialShareUrl, 0, 500)
            : ($existing && !empty($existing['official_share_url']) ? (string)$existing['official_share_url'] : null);

        db()->prepare(
            'INSERT INTO vault_chatgpt_chats (user_id, profile_id, chat_id, title, url, official_share_url)
             VALUES (?, ?, ?, ?, ?, ?)
             ON DUPLICATE KEY UPDATE
               title = VALUES(title),
               url = VALUES(url),
               official_share_url = COALESCE(VALUES(official_share_url), official_share_url),
               profile_id = COALESCE(VALUES(profile_id), profile_id)'
        )->execute([$targetUserId, $profileId, $chatId, $finalTitle, mb_substr($url, 0, 500), $finalShare]);

        json_response(['ok' => true, 'chatId' => $chatId, 'title' => $finalTitle, 'officialShareUrl' => $finalShare ?: '']);
    }

    // ChatGPT Isolated Chats: Save official share URL
    if ($method === 'POST' && preg_match('#^chatgpt-chats/([A-Za-z0-9_-]+)/share$#', $route, $m)) {
        $user = require_auth();
        $chatId = $m[1];
        $body = json_input();
        $shareUrl = trim((string)($body['officialShareUrl'] ?? ''));
        if (!preg_match('#^https://(?:chatgpt\.com|chat\.openai\.com)/share/[A-Za-z0-9_-]+#i', $shareUrl)) {
            json_response(['error' => 'Invalid official ChatGPT share URL.'], 400);
        }
        if (($user['role'] ?? 'user') === 'admin') {
            db()->prepare('UPDATE vault_chatgpt_chats SET official_share_url = ? WHERE chat_id = ?')
                ->execute([mb_substr($shareUrl, 0, 500), $chatId]);
        } else {
            db()->prepare('UPDATE vault_chatgpt_chats SET official_share_url = ? WHERE chat_id = ? AND user_id = ?')
                ->execute([mb_substr($shareUrl, 0, 500), $chatId, (int)$user['id']]);
        }
        json_response(['ok' => true, 'chatId' => $chatId, 'officialShareUrl' => $shareUrl]);
    }

    // ChatGPT Isolated Chats: Toggle pin
    if ($method === 'POST' && preg_match('#^chatgpt-chats/([A-Za-z0-9_-]+)/pin$#', $route, $m)) {
        $user = require_auth();
        $chatId = $m[1];
        $body = json_input();
        $pinned = !empty($body['pinned']) ? 1 : 0;
        if (($user['role'] ?? 'user') === 'admin') {
            db()->prepare('UPDATE vault_chatgpt_chats SET pinned = ? WHERE chat_id = ?')->execute([$pinned, $chatId]);
        } else {
            db()->prepare('UPDATE vault_chatgpt_chats SET pinned = ? WHERE chat_id = ? AND user_id = ?')->execute([$pinned, $chatId, (int)$user['id']]);
        }
        json_response(['ok' => true, 'chatId' => $chatId, 'pinned' => (bool)$pinned]);
    }

    // ChatGPT Isolated Chats: Delete
    if ($method === 'DELETE' && preg_match('#^chatgpt-chats/([A-Za-z0-9_-]+)$#', $route, $m)) {
        $user = require_auth();
        $chatId = $m[1];
        if (($user['role'] ?? 'user') === 'admin') {
            db()->prepare('DELETE FROM vault_chatgpt_chats WHERE chat_id = ?')->execute([$chatId]);
        } else {
            db()->prepare('DELETE FROM vault_chatgpt_chats WHERE chat_id = ? AND user_id = ?')->execute([$chatId, (int)$user['id']]);
        }
        json_response(['ok' => true]);
    }

    // Shared Bookmarks: List (all authenticated vault_users)
    if ($method === 'GET' && $route === 'bookmarks') {
        require_auth();
        $rows = db()->query('SELECT id, title, url, sort_order, created_at FROM vault_shared_bookmarks ORDER BY sort_order ASC, id ASC')->fetchAll();
        $bookmarks = array_map(static fn(array $r): array => [
            'id' => (int)$r['id'],
            'title' => $r['title'],
            'url' => $r['url'],
            'sortOrder' => (int)$r['sort_order'],
        ], $rows);
        json_response(['bookmarks' => $bookmarks]);
    }

    // Shared Bookmarks: Add (Admin only)
    if ($method === 'POST' && $route === 'bookmarks') {
        require_admin();
        $body = json_input();
        $title = trim((string)($body['title'] ?? ''));
        $url = trim((string)($body['url'] ?? ''));
        if ($url === '') json_response(['error' => 'URL is required.'], 400);
        if (!preg_match('#^https?://#i', $url)) $url = 'https://' . $url;
        if ($title === '') $title = parse_url($url, PHP_URL_HOST) ?: $url;
        $stmt = db()->prepare('INSERT INTO vault_shared_bookmarks (title, url) VALUES (?, ?)');
        $stmt->execute([mb_substr($title, 0, 160), mb_substr($url, 0, 1000)]);
        json_response(['ok' => true, 'bookmark' => ['id' => (int)db()->lastInsertId(), 'title' => $title, 'url' => $url]], 201);
    }

    // Shared Bookmarks: Delete (Admin only)
    if ($method === 'DELETE' && preg_match('#^bookmarks/(\d+)$#', $route, $m)) {
        require_admin();
        db()->prepare('DELETE FROM vault_shared_bookmarks WHERE id = ?')->execute([(int)$m[1]]);
        json_response(['ok' => true]);
    }

    // Proxies: List (own proxies + admin shared proxies if allowed) / Save / Delete
    if ($method === 'GET' && $route === 'proxies') {
        $user = require_auth();
        $userId = (int)$user['id'];
        $isAdmin = ($user['role'] ?? 'user') === 'admin';
        $allowShared = $isAdmin || !empty($user['allow_shared_proxies']);

        if ($allowShared) {
            $stmt = db()->prepare(
                'SELECT * FROM vault_proxies WHERE user_id = ? OR is_shared = 1 ORDER BY is_shared DESC, updated_at DESC'
            );
            $stmt->execute([$userId]);
        } else {
            $stmt = db()->prepare('SELECT * FROM vault_proxies WHERE user_id = ? ORDER BY updated_at DESC');
            $stmt->execute([$userId]);
        }

        $proxies = array_map(static function (array $r) use ($userId): array {
            $isOwner = (int)$r['user_id'] === $userId;
            return [
                'id' => $r['id'],
                'name' => $r['name'],
                'protocol' => $r['protocol'],
                'host' => $r['host'],
                'port' => (int)$r['port'],
                'username' => $r['username'],
                'password' => $r['password'],
                'country' => $r['country'],
                'changeIpUrl' => $r['change_ip_url'],
                'wireguardEncrypted' => (string)($r['wireguard_encrypted'] ?? ''),
                'isShared' => (bool)($r['is_shared'] ?? false),
                'isOwner' => $isOwner,
            ];
        }, $stmt->fetchAll());
        json_response(['proxies' => $proxies]);
    }

    if ($method === 'POST' && $route === 'proxies/save') {
        $user = require_auth();
        $userId = (int)$user['id'];
        $isAdmin = ($user['role'] ?? 'user') === 'admin';
        $px = json_input();
        $id = trim((string)($px['id'] ?? ''));
        $proto = strtolower((string)($px['protocol'] ?? 'http'));
        $host = trim((string)($px['host'] ?? ''));
        if ($proto === 'wireguard' && $host === '') {
            $host = 'WireGuard Tunnel';
        }
        if ($id === '' || $host === '') {
            json_response(['error' => 'Proxy id and host are required.'], 400);
        }

        // Prevent non-owner from overwriting someone else's proxy
        $exist = db()->prepare('SELECT user_id FROM vault_proxies WHERE id = ? LIMIT 1');
        $exist->execute([$id]);
        $exRow = $exist->fetch();
        if ($exRow && (int)$exRow['user_id'] !== $userId) {
            json_response(['error' => 'Forbidden: cannot modify another user\'s proxy.'], 403);
        }

        $isShared = $isAdmin && !empty($px['isShared']) ? 1 : 0;
        $port = $proto === 'wireguard' ? 0 : max(1, (int)($px['port'] ?? 8080));
        $stmt = db()->prepare(
            'INSERT INTO vault_proxies (id, user_id, name, protocol, host, port, username, password, country, change_ip_url, wireguard_encrypted, is_shared)
             VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?)
             ON DUPLICATE KEY UPDATE
               name = VALUES(name), protocol = VALUES(protocol), host = VALUES(host),
               port = VALUES(port), username = VALUES(username), password = VALUES(password),
               country = VALUES(country), change_ip_url = VALUES(change_ip_url),
               wireguard_encrypted = VALUES(wireguard_encrypted), is_shared = VALUES(is_shared)'
        );
        $stmt->execute([
            $id, $userId,
            (string)($px['name'] ?? ''), $proto,
            $host, $port,
            (string)($px['username'] ?? ''), (string)($px['password'] ?? ''),
            (string)($px['country'] ?? ''), (string)($px['changeIpUrl'] ?? ''),
            (string)($px['wireguardEncrypted'] ?? ''),
            $isShared,
        ]);
        json_response(['ok' => true, 'id' => $id, 'isShared' => (bool)$isShared]);
    }

    if ($method === 'DELETE' && preg_match('#^proxies/([^/]+)$#', $route, $m)) {
        $user = require_auth();
        db()->prepare('DELETE FROM vault_proxies WHERE user_id = ? AND id = ?')
            ->execute([(int)$user['id'], $m[1]]);
        json_response(['ok' => true]);
    }

    json_response(['error' => "Endpoint not found: {$method} /api/{$route}"], 404);
} catch (Throwable $e) {
    json_response(['error' => 'Server error: ' . $e->getMessage()], 500);
}
