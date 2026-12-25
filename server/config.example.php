<?php
// Copy this file to config.php on Hostinger and fill in your DB password.
// NEVER commit config.php to Git!

return [
    'db_host' => 'localhost',
    'db_name' => 'u181781564_antidetect',
    'db_user' => 'u181781564_antidetect',
    'db_pass' => 'REPLACE_WITH_YOUR_DB_PASSWORD',
    'app_name' => 'AntiDetect',
    // Set to false in production once all accounts are created if you want invite-only
    'allow_registration' => true,
    // Session token lifetime in days
    'token_ttl_days' => 30,
];
