<?php

declare(strict_types=1);

function get_smtp_settings(): array
{
    $keys = [
        'smtp_host',
        'smtp_port',
        'smtp_encryption',
        'smtp_user',
        'smtp_pass',
        'smtp_from_email',
        'smtp_from_name',
        'signup_enabled',
    ];
    $placeholders = implode(',', array_fill(0, count($keys), '?'));
    $stmt = db()->prepare("SELECT setting_key, setting_value FROM vault_app_settings WHERE setting_key IN ({$placeholders})");
    $stmt->execute($keys);
    $map = [];
    foreach ($stmt->fetchAll() as $row) {
        $map[$row['setting_key']] = (string)$row['setting_value'];
    }

    return [
        'host' => trim($map['smtp_host'] ?? ''),
        'port' => isset($map['smtp_port']) && is_numeric($map['smtp_port']) ? (int)$map['smtp_port'] : 587,
        'encryption' => in_array(strtolower($map['smtp_encryption'] ?? 'tls'), ['tls', 'ssl', 'none'], true)
            ? strtolower($map['smtp_encryption'] ?? 'tls')
            : 'tls',
        'username' => trim($map['smtp_user'] ?? ''),
        'password' => (string)($map['smtp_pass'] ?? ''),
        'fromEmail' => trim($map['smtp_from_email'] ?? ''),
        'fromName' => trim($map['smtp_from_name'] ?? 'ProfileVault'),
        'signupEnabled' => !isset($map['signup_enabled']) || $map['signup_enabled'] !== '0',
    ];
}

function smtp_read_line($socket): string
{
    $data = '';
    while (!feof($socket)) {
        $line = fgets($socket, 515);
        if ($line === false) {
            break;
        }
        $data .= $line;
        if (strlen($line) >= 4 && $line[3] === ' ') {
            break;
        }
    }
    return $data;
}

function smtp_expect($socket, array $validCodes, string $context): string
{
    $resp = smtp_read_line($socket);
    $code = (int)substr(trim($resp), 0, 3);
    if (!in_array($code, $validCodes, true)) {
        $msg = trim($resp) ?: 'empty response';
        throw new RuntimeException("SMTP {$context} failed ({$code}): {$msg}");
    }
    return $resp;
}

function smtp_cmd($socket, string $cmd, array $validCodes, string $context): string
{
    fwrite($socket, $cmd . "\r\n");
    return smtp_expect($socket, $validCodes, $context);
}

/**
 * Zero-dependency SMTP email sender using PHP streams (works on Hostinger shared hosting).
 */
function send_smtp_mail(string $toEmail, string $subject, string $htmlBody, ?array $override = null): void
{
    $cfg = $override ?? get_smtp_settings();
    $host = trim((string)($cfg['host'] ?? ''));
    $port = max(1, (int)($cfg['port'] ?? 587));
    $enc = strtolower((string)($cfg['encryption'] ?? 'tls'));
    // Auto-match standard SMTP ports so mismatched UI selection never causes empty banner
    if ($port === 465 && $enc !== 'ssl') {
        $enc = 'ssl';
    } elseif ($port === 587 && $enc === 'ssl') {
        $enc = 'tls';
    }
    $user = trim((string)($cfg['username'] ?? ''));
    $pass = (string)($cfg['password'] ?? '');
    $fromEmail = trim((string)($cfg['fromEmail'] ?? $user));
    $fromName = trim((string)($cfg['fromName'] ?? 'ProfileVault'));

    if ($host === '' || $fromEmail === '') {
        throw new RuntimeException('SMTP is not configured yet. Please ask the administrator to configure SMTP settings.');
    }

    $remote = ($enc === 'ssl' ? 'ssl://' : 'tcp://') . $host . ':' . $port;
    $ctx = stream_context_create([
        'ssl' => [
            'verify_peer' => true,
            'verify_peer_name' => true,
            'allow_self_signed' => false,
        ],
    ]);

    $errno = 0;
    $errstr = '';
    $socket = @stream_socket_client($remote, $errno, $errstr, 15, STREAM_CLIENT_CONNECT, $ctx);
    if (!$socket) {
        throw new RuntimeException("SMTP connection failed: {$errstr} ({$errno})");
    }
    stream_set_timeout($socket, 15);

    try {
        smtp_expect($socket, [220], 'banner');
        $ehloHost = $_SERVER['SERVER_NAME'] ?? 'profilevault.local';
        smtp_cmd($socket, "EHLO {$ehloHost}", [250], 'EHLO');

        if ($enc === 'tls') {
            smtp_cmd($socket, 'STARTTLS', [220], 'STARTTLS');
            $crypto = @stream_socket_enable_crypto($socket, true, STREAM_CRYPTO_METHOD_TLS_CLIENT);
            if ($crypto !== true) {
                throw new RuntimeException('SMTP STARTTLS handshake failed.');
            }
            smtp_cmd($socket, "EHLO {$ehloHost}", [250], 'EHLO after STARTTLS');
        }

        if ($user !== '' || $pass !== '') {
            smtp_cmd($socket, 'AUTH LOGIN', [334], 'AUTH LOGIN');
            smtp_cmd($socket, base64_encode($user), [334], 'username');
            smtp_cmd($socket, base64_encode($pass), [235], 'password');
        }

        smtp_cmd($socket, "MAIL FROM:<{$fromEmail}>", [250], 'MAIL FROM');
        smtp_cmd($socket, "RCPT TO:<{$toEmail}>", [250, 251], 'RCPT TO');
        smtp_cmd($socket, 'DATA', [354], 'DATA');

        $encodedName = '=?UTF-8?B?' . base64_encode($fromName) . '?=';
        $encodedSubj = '=?UTF-8?B?' . base64_encode($subject) . '?=';
        $boundary = 'pv_' . bin2hex(random_bytes(8));
        $plain = trim(strip_tags(str_replace(['<br>', '<br/>', '<br />', '</p>'], "\n", $htmlBody)));

        $headers = [
            "Date: " . date('r'),
            "From: {$encodedName} <{$fromEmail}>",
            "To: <{$toEmail}>",
            "Subject: {$encodedSubj}",
            'MIME-Version: 1.0',
            "Content-Type: multipart/alternative; boundary=\"{$boundary}\"",
            'X-Mailer: ProfileVault-SMTP',
        ];

        $message = implode("\r\n", $headers) . "\r\n\r\n"
            . "--{$boundary}\r\n"
            . "Content-Type: text/plain; charset=UTF-8\r\n"
            . "Content-Transfer-Encoding: base64\r\n\r\n"
            . chunk_split(base64_encode($plain)) . "\r\n"
            . "--{$boundary}\r\n"
            . "Content-Type: text/html; charset=UTF-8\r\n"
            . "Content-Transfer-Encoding: base64\r\n\r\n"
            . chunk_split(base64_encode($htmlBody)) . "\r\n"
            . "--{$boundary}--\r\n.\r\n";

        fwrite($socket, $message);
        smtp_expect($socket, [250], 'message body');
        @fwrite($socket, "QUIT\r\n");
    } finally {
        fclose($socket);
    }
}
