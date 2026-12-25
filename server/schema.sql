-- AntiDetect Cloud Sync & Auth Schema (MySQL 8 / MariaDB)
-- Import this file via Hostinger phpMyAdmin into u181781564_antidetect

CREATE TABLE IF NOT EXISTS vault_users (
    id BIGINT UNSIGNED AUTO_INCREMENT PRIMARY KEY,
    email VARCHAR(190) NOT NULL UNIQUE,
    password_hash VARCHAR(255) NOT NULL,
    display_name VARCHAR(120) NOT NULL DEFAULT '',
    totp_secret VARCHAR(64) NULL,
    totp_enabled TINYINT(1) NOT NULL DEFAULT 0,
    role ENUM('admin', 'user') NOT NULL DEFAULT 'user',
    credits INT NOT NULL DEFAULT 100,
    generation_cost INT NOT NULL DEFAULT 10,
    created_at TIMESTAMP DEFAULT CURRENT_TIMESTAMP,
    updated_at TIMESTAMP DEFAULT CURRENT_TIMESTAMP ON UPDATE CURRENT_TIMESTAMP
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;

CREATE TABLE IF NOT EXISTS vault_credit_logs (
    id BIGINT UNSIGNED AUTO_INCREMENT PRIMARY KEY,
    user_id BIGINT UNSIGNED NOT NULL,
    amount INT NOT NULL,
    reason VARCHAR(64) NOT NULL,
    ref_key VARCHAR(120) NULL,
    status ENUM('reserved', 'committed', 'refunded', 'adjusted') NOT NULL DEFAULT 'reserved',
    created_at TIMESTAMP DEFAULT CURRENT_TIMESTAMP,
    INDEX idx_cl_user (user_id),
    CONSTRAINT fk_cl_user FOREIGN KEY (user_id) REFERENCES vault_users(id) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;

CREATE TABLE IF NOT EXISTS vault_global_policies (
    id TINYINT UNSIGNED PRIMARY KEY DEFAULT 1,
    lock_devtools TINYINT(1) NOT NULL DEFAULT 1,
    block_extensions TINYINT(1) NOT NULL DEFAULT 1,
    blocked_urls_json TEXT NOT NULL,
    allowed_urls_json TEXT NOT NULL,
    default_start_url VARCHAR(500) NOT NULL DEFAULT '',
    updated_at TIMESTAMP DEFAULT CURRENT_TIMESTAMP ON UPDATE CURRENT_TIMESTAMP
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;

CREATE TABLE IF NOT EXISTS vault_user_profiles (
    user_id BIGINT UNSIGNED NOT NULL,
    profile_id VARCHAR(32) NOT NULL,
    assigned_at TIMESTAMP DEFAULT CURRENT_TIMESTAMP,
    PRIMARY KEY (user_id, profile_id),
    INDEX idx_up_profile (profile_id),
    CONSTRAINT fk_up_user FOREIGN KEY (user_id) REFERENCES vault_users(id) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;

CREATE TABLE IF NOT EXISTS vault_flow_projects (
    id BIGINT UNSIGNED AUTO_INCREMENT PRIMARY KEY,
    user_id BIGINT UNSIGNED NOT NULL,
    profile_id VARCHAR(32) NULL,
    project_key VARCHAR(190) NOT NULL,
    title VARCHAR(255) NOT NULL DEFAULT 'Untitled Project',
    url VARCHAR(1000) NOT NULL,
    created_at TIMESTAMP DEFAULT CURRENT_TIMESTAMP,
    updated_at TIMESTAMP DEFAULT CURRENT_TIMESTAMP ON UPDATE CURRENT_TIMESTAMP,
    UNIQUE KEY uniq_user_project (user_id, project_key),
    INDEX idx_fp_user (user_id),
    CONSTRAINT fk_fp_user FOREIGN KEY (user_id) REFERENCES vault_users(id) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;

INSERT IGNORE INTO vault_global_policies (id, lock_devtools, block_extensions, blocked_urls_json)
VALUES (1, 1, 1, '["chrome://extensions","chrome://extensions/*"]');

CREATE TABLE IF NOT EXISTS vault_auth_sessions (
    id BIGINT UNSIGNED AUTO_INCREMENT PRIMARY KEY,
    user_id BIGINT UNSIGNED NOT NULL,
    token_hash CHAR(64) NOT NULL UNIQUE,
    device_name VARCHAR(120) NOT NULL DEFAULT 'Windows Desktop',
    expires_at DATETIME NOT NULL,
    created_at TIMESTAMP DEFAULT CURRENT_TIMESTAMP,
    INDEX idx_sessions_user (user_id),
    CONSTRAINT fk_sessions_user FOREIGN KEY (user_id) REFERENCES vault_users(id) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;

CREATE TABLE IF NOT EXISTS vault_pending_2fa (
    id BIGINT UNSIGNED AUTO_INCREMENT PRIMARY KEY,
    user_id BIGINT UNSIGNED NOT NULL,
    challenge_hash CHAR(64) NOT NULL UNIQUE,
    expires_at DATETIME NOT NULL,
    created_at TIMESTAMP DEFAULT CURRENT_TIMESTAMP,
    INDEX idx_p2fa_user (user_id),
    CONSTRAINT fk_p2fa_user FOREIGN KEY (user_id) REFERENCES vault_users(id) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;

CREATE TABLE IF NOT EXISTS vault_profiles (
    id VARCHAR(32) NOT NULL,
    user_id BIGINT UNSIGNED NOT NULL,
    name VARCHAR(160) NOT NULL,
    notes TEXT NULL,
    tags_json TEXT NULL,
    folder VARCHAR(80) NOT NULL DEFAULT 'Default',
    platform VARCHAR(32) NOT NULL DEFAULT 'windows',
    platform_version VARCHAR(32) NOT NULL DEFAULT '15.0.0',
    browser_brand VARCHAR(32) NOT NULL DEFAULT 'Chrome',
    cpu_cores INT NOT NULL DEFAULT 8,
    seed INT NOT NULL,
    timezone VARCHAR(64) NOT NULL DEFAULT 'America/New_York',
    language VARCHAR(32) NOT NULL DEFAULT 'en-US',
    country VARCHAR(8) NOT NULL DEFAULT 'US',
    start_url VARCHAR(500) NOT NULL DEFAULT 'https://browserleaks.com/ip',
    proxy_id VARCHAR(32) NULL,
    proxy_override VARCHAR(255) NOT NULL DEFAULT '',
    allowed_urls_json TEXT NULL,
    last_launched_at DATETIME NULL,
    created_at DATETIME NOT NULL,
    updated_at TIMESTAMP DEFAULT CURRENT_TIMESTAMP ON UPDATE CURRENT_TIMESTAMP,
    PRIMARY KEY (user_id, id),
    CONSTRAINT fk_profiles_user FOREIGN KEY (user_id) REFERENCES vault_users(id) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;

CREATE TABLE IF NOT EXISTS vault_proxies (
    id VARCHAR(32) NOT NULL,
    user_id BIGINT UNSIGNED NOT NULL,
    name VARCHAR(120) NOT NULL DEFAULT '',
    protocol VARCHAR(16) NOT NULL DEFAULT 'http',
    host VARCHAR(255) NOT NULL,
    port INT NOT NULL DEFAULT 8080,
    username VARCHAR(190) NOT NULL DEFAULT '',
    password VARCHAR(190) NOT NULL DEFAULT '',
    country VARCHAR(8) NOT NULL DEFAULT '',
    change_ip_url VARCHAR(500) NOT NULL DEFAULT '',
    updated_at TIMESTAMP DEFAULT CURRENT_TIMESTAMP ON UPDATE CURRENT_TIMESTAMP,
    PRIMARY KEY (user_id, id),
    CONSTRAINT fk_proxies_user FOREIGN KEY (user_id) REFERENCES vault_users(id) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;

CREATE TABLE IF NOT EXISTS vault_profile_cookies (
    user_id BIGINT UNSIGNED NOT NULL,
    profile_id VARCHAR(32) NOT NULL,
    encrypted_payload LONGTEXT NOT NULL,
    cookie_count INT NOT NULL DEFAULT 0,
    updated_at TIMESTAMP DEFAULT CURRENT_TIMESTAMP ON UPDATE CURRENT_TIMESTAMP,
    PRIMARY KEY (user_id, profile_id),
    CONSTRAINT fk_cookies_profile FOREIGN KEY (user_id, profile_id)
        REFERENCES vault_profiles(user_id, id) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;

CREATE TABLE IF NOT EXISTS vault_app_settings (
    setting_key VARCHAR(64) PRIMARY KEY,
    setting_value VARCHAR(255) NOT NULL,
    updated_at TIMESTAMP DEFAULT CURRENT_TIMESTAMP ON UPDATE CURRENT_TIMESTAMP
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;

CREATE TABLE IF NOT EXISTS vault_chatgpt_chats (
    id BIGINT UNSIGNED AUTO_INCREMENT PRIMARY KEY,
    user_id BIGINT UNSIGNED NOT NULL,
    profile_id VARCHAR(32) NULL,
    chat_id VARCHAR(120) NOT NULL,
    title VARCHAR(255) NOT NULL DEFAULT 'New Chat',
    url VARCHAR(500) NOT NULL,
    official_share_url VARCHAR(500) NULL,
    pinned TINYINT(1) NOT NULL DEFAULT 0,
    created_at TIMESTAMP DEFAULT CURRENT_TIMESTAMP,
    updated_at TIMESTAMP DEFAULT CURRENT_TIMESTAMP ON UPDATE CURRENT_TIMESTAMP,
    UNIQUE KEY uniq_chatgpt_chat_id (chat_id),
    INDEX idx_cgpt_user (user_id),
    CONSTRAINT fk_cgpt_user FOREIGN KEY (user_id) REFERENCES vault_users(id) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;

CREATE TABLE IF NOT EXISTS vault_shared_bookmarks (
    id BIGINT UNSIGNED AUTO_INCREMENT PRIMARY KEY,
    title VARCHAR(160) NOT NULL,
    url VARCHAR(1000) NOT NULL,
    sort_order INT NOT NULL DEFAULT 0,
    created_at TIMESTAMP DEFAULT CURRENT_TIMESTAMP
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;
