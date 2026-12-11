<?php
declare(strict_types=1);

// Generated allowlist: each ID maps to one published, immutable static file.
$files = [
/* FILECAT_ALLOWLIST */
];

header('Cache-Control: no-store');
header('X-Content-Type-Options: nosniff');
header('Referrer-Policy: no-referrer');
if (($_SERVER['REQUEST_METHOD'] ?? '') !== 'GET') {
    header('Allow: GET');
    http_response_code(405);
    exit;
}
if (count($_GET) > 1 || (count($_GET) === 1 && !array_key_exists('id', $_GET))) {
    http_response_code(400);
    exit;
}
$id = $_GET['id'] ?? null;
if ($id !== null && (!is_string($id) || !preg_match('/\A[0-9a-f]{24}\z/D', $id) || !isset($files[$id]))) {
    http_response_code(404);
    exit;
}

try {
    // This file is outside public_html and returns only DSN, user and password.
    $config = @require dirname(__DIR__, 2) . '/data/filecat-download-counter.php';
    if (!is_array($config) || !isset($config['dsn'], $config['user'], $config['password'])) {
        throw new RuntimeException('counter configuration');
    }
    $db = new PDO($config['dsn'], $config['user'], $config['password'], [
        PDO::ATTR_ERRMODE => PDO::ERRMODE_EXCEPTION,
        PDO::ATTR_EMULATE_PREPARES => false,
        PDO::ATTR_TIMEOUT => 2,
    ]);
    if ($id !== null) {
        $stmt = $db->prepare('INSERT INTO filecat_downloads (id, starts) VALUES (?, 1) '
            . 'ON DUPLICATE KEY UPDATE starts = starts + 1');
        $stmt->execute([$id]);
    } else {
        $stmt = $db->query('SELECT id, starts FROM filecat_downloads');
        $counts = array_fill_keys(array_keys($files), 0);
        foreach ($stmt as $row) {
            if (isset($files[$row['id']])) {
                $counts[$row['id']] = (int) $row['starts'];
            }
        }
        header('Content-Type: application/json; charset=utf-8');
        echo json_encode($counts, JSON_THROW_ON_ERROR);
        exit;
    }
} catch (Throwable $error) {
    // A counter outage must not block a release file. Do not echo or log request details.
    if ($id === null) {
        http_response_code(503);
        exit;
    }
}

header('Location: ' . $files[$id], true, 302);
