<?php

declare(strict_types=1);

function bearer_token(): ?string
{
    $header = $_SERVER['HTTP_AUTHORIZATION']
        ?? $_SERVER['REDIRECT_HTTP_AUTHORIZATION']
        ?? '';
    if (preg_match('/Bearer\s+(\S+)/i', $header, $m)) {
        return trim($m[1]);
    }
    return null;
}

function create_session_token(int $userId, string $deviceName = 'Windows Desktop'): string
{
    $cfg = app_config();
    $ttlDays = max(1, (int)($cfg['token_ttl_days'] ?? 30));
    $rawToken = bin2hex(random_bytes(32));
    $hash = hash('sha256', $rawToken);
    $expires = (new DateTimeImmutable("+{$ttlDays} days"))->format('Y-m-d H:i:s');

    $stmt = db()->prepare(
        'INSERT INTO vault_auth_sessions (user_id, token_hash, device_name, expires_at) VALUES (?, ?, ?, ?)'
    );
    $stmt->execute([$userId, $hash, mb_substr($deviceName, 0, 120), $expires]);
    return $rawToken;
}

function create_pending_2fa(int $userId): string
{
    $raw = bin2hex(random_bytes(24));
    $hash = hash('sha256', $raw);
    $expires = (new DateTimeImmutable('+5 minutes'))->format('Y-m-d H:i:s');

    $stmt = db()->prepare(
        'INSERT INTO vault_pending_2fa (user_id, challenge_hash, expires_at) VALUES (?, ?, ?)'
    );
    $stmt->execute([$userId, $hash, $expires]);
    return $raw;
}

function require_auth(): array
{
    $token = bearer_token();
    if (!$token) {
        json_response(['error' => 'Unauthorized: missing token.'], 401);
    }

    $hash = hash('sha256', $token);
    $stmt = db()->prepare(
        'SELECT u.id, u.email, u.display_name, u.totp_enabled, u.totp_secret, u.role,
                u.credits, u.generation_cost, u.plan, u.plan_id, u.max_profiles,
                u.allow_shared_proxies, u.status, u.email_verified
         FROM vault_auth_sessions s
         JOIN vault_users u ON u.id = s.user_id
         WHERE s.token_hash = ? AND s.expires_at > NOW()
         LIMIT 1'
    );
    $stmt->execute([$hash]);
    $user = $stmt->fetch();

    if (!$user) {
        json_response(['error' => 'Unauthorized: session expired or invalid.'], 401);
    }
    if (($user['status'] ?? 'active') !== 'active') {
        json_response(['error' => 'Your account has been suspended. Contact the administrator.'], 403);
    }
    return $user;
}

function format_user(array $u): array
{
    $role = $u['role'] ?? 'user';
    return [
        'id' => (int)$u['id'],
        'email' => $u['email'],
        'displayName' => $u['display_name'] ?? '',
        'totpEnabled' => (bool)$u['totp_enabled'],
        'role' => $role,
        'plan' => (string)($u['plan'] ?? ($role === 'admin' ? 'Admin' : 'Free')),
        'planId' => isset($u['plan_id']) && $u['plan_id'] !== null ? (int)$u['plan_id'] : null,
        'maxProfiles' => $role === 'admin' ? -1 : (isset($u['max_profiles']) ? (int)$u['max_profiles'] : 3),
        'allowSharedProxies' => $role === 'admin' ? true : (bool)($u['allow_shared_proxies'] ?? false),
        'status' => (string)($u['status'] ?? 'active'),
        'emailVerified' => isset($u['email_verified']) ? (bool)$u['email_verified'] : true,
        'credits' => isset($u['credits']) ? (int)$u['credits'] : 100,
        'generationCost' => isset($u['generation_cost']) ? (int)$u['generation_cost'] : 10,
    ];
}

function require_admin(): array
{
    $user = require_auth();
    if (($user['role'] ?? 'user') !== 'admin') {
        json_response(['error' => 'Forbidden: Admin access required.'], 403);
    }
    return $user;
}
