package com.chino.siglus;

import android.app.Activity;
import android.content.Intent;
import android.os.Bundle;
import android.os.SystemClock;
import android.system.Os;
import android.view.Gravity;
import android.widget.Button;
import android.widget.LinearLayout;
import android.widget.ProgressBar;
import android.widget.TextView;

import java.io.File;
import java.io.FileOutputStream;
import java.io.IOException;
import java.io.InputStream;
import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.security.MessageDigest;
import java.util.Enumeration;
import java.util.HashSet;
import java.util.Locale;
import java.util.Map;
import java.util.Properties;
import java.util.Set;
import java.util.TreeMap;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;
import java.util.zip.ZipEntry;
import java.util.zip.ZipFile;

public final class RewriteBootstrap extends Activity {
    private static final String PAYLOAD = "assets/rewrite/data/";
    private static final String PART_INFO = "assets/rewrite/set.properties";
    private static final ExecutorService IMPORT_QUEUE = Executors.newSingleThreadExecutor();

    private TextView status;
    private ProgressBar bar;
    private Button retry;

    @Override protected void onCreate(Bundle state) {
        super.onCreate(state);
        status = new TextView(this);
        status.setTextSize(18);
        status.setGravity(Gravity.CENTER);
        bar = new ProgressBar(this, null, android.R.attr.progressBarStyleHorizontal);
        bar.setMax(1000);
        retry = new Button(this);
        retry.setText("Retry");
        retry.setOnClickListener(view -> prepare());

        int padding = (int) (32 * getResources().getDisplayMetrics().density);
        LinearLayout panel = new LinearLayout(this);
        panel.setOrientation(LinearLayout.VERTICAL);
        panel.setGravity(Gravity.CENTER);
        panel.setPadding(padding, padding, padding, padding);
        panel.addView(status, -1, -2);
        panel.addView(bar, -1, -2);
        panel.addView(retry, -2, -2);
        setContentView(panel);
        prepare();
    }

    private void prepare() {
        status.setText("Preparing Rewrite+");
        bar.setProgress(0);
        bar.setVisibility(ProgressBar.VISIBLE);
        retry.setVisibility(Button.GONE);
        IMPORT_QUEUE.execute(() -> {
            try {
                File game = prepareGame();
                runOnUiThread(() -> {
                    if (isFinishing() || isDestroyed()) return;
                    Intent launch = new Intent(this, SiglusGameActivity.class);
                    launch.putExtra(SiglusGameActivity.GAME_ROOT, game.getAbsolutePath());
                    startActivity(launch);
                    finish();
                });
            } catch (Exception error) {
                android.util.Log.e("RewritePlus", "Preparing game data failed", error);
                runOnUiThread(() -> {
                    if (isFinishing() || isDestroyed()) return;
                    status.setText(error.getMessage());
                    bar.setVisibility(ProgressBar.GONE);
                    retry.setVisibility(Button.VISIBLE);
                });
            }
        });
    }

    private File prepareGame() throws Exception {
        Properties info;
        try (InputStream input = getAssets().open("rewrite/payload.properties")) {
            info = readProperties(input);
        }
        if (!"1".equals(info.getProperty("format"))) throw new IOException("Unrecognized game data format.");
        String id = info.getProperty("id", "");
        int count = Integer.parseInt(info.getProperty("splits"));
        int expectedFiles = Integer.parseInt(info.getProperty("files"));
        long expectedBytes = Long.parseLong(info.getProperty("bytes"));
        Map<Integer, String> splitFiles = findSplits(count, info.getProperty("set", ""));

        File game = new File(getNoBackupFilesDir(), "rewrite-game").getCanonicalFile();
        File ready = new File(game, ".payload-id");
        if (ready.isFile() && id.equals(new String(Files.readAllBytes(ready.toPath()), StandardCharsets.UTF_8))
                && new File(game, "Scene.pck").isFile() && new File(game, "Gameexe.dat").isFile()) {
            return game;
        }
        Files.createDirectories(game.toPath());
        Files.deleteIfExists(ready.toPath());
        File temporary = new File(game, ".unpacking");
        MessageDigest hash = MessageDigest.getInstance("SHA-256");
        byte[] buffer = new byte[1024 * 1024];
        long written = 0;
        long lastProgress = 0;
        Set<String> names = new HashSet<>();
        for (String split : splitFiles.values()) {
            try (ZipFile zip = new ZipFile(split)) {
                Enumeration<? extends ZipEntry> entries = zip.entries();
                while (entries.hasMoreElements()) {
                    ZipEntry entry = entries.nextElement();
                    if (!entry.getName().startsWith(PAYLOAD) || entry.isDirectory()) continue;
                    String relative = entry.getName().substring(PAYLOAD.length());
                    File target = new File(game, relative).getCanonicalFile();
                    if (!target.toPath().startsWith(game.toPath()) || target.equals(game) || !names.add(relative))
                        throw new IOException("Invalid or duplicate game file in an asset APK.");
                    Files.createDirectories(target.getParentFile().toPath());
                    hash.update((relative + "\0" + entry.getSize() + "\0").getBytes(StandardCharsets.UTF_8));
                    long copied = 0;
                    try (InputStream input = zip.getInputStream(entry); FileOutputStream output = new FileOutputStream(temporary)) {
                        int n;
                        while ((n = input.read(buffer)) != -1) {
                            output.write(buffer, 0, n);
                            hash.update(buffer, 0, n);
                            copied += n;
                            written += n;
                            long now = SystemClock.uptimeMillis();
                            if (now - lastProgress >= 250) {
                                publishProgress(written, expectedBytes);
                                lastProgress = now;
                            }
                        }
                    } catch (IOException error) {
                        throw new IOException("Could not prepare game files. Check available storage and retry.", error);
                    }
                    if (copied != entry.getSize()) throw new IOException("Damaged game file: " + relative);
                    Os.rename(temporary.getPath(), target.getPath());
                }
            }
        }
        if (written != expectedBytes || names.size() != expectedFiles || !id.equals(hex(hash.digest())))
            throw new IOException("Game files did not pass verification. Reinstall the APK set.");
        Files.write(temporary.toPath(), id.getBytes(StandardCharsets.UTF_8));
        Os.rename(temporary.getPath(), ready.getPath());
        return game;
    }

    private Map<Integer, String> findSplits(int expectedCount, String set) throws IOException {
        Map<Integer, String> parts = new TreeMap<>();
        String[] paths = getApplicationInfo().splitSourceDirs;
        if (paths != null) {
            for (String path : paths) {
                try (ZipFile zip = new ZipFile(path)) {
                    ZipEntry metadata = zip.getEntry(PART_INFO);
                    if (metadata == null) continue;
                    try (InputStream input = zip.getInputStream(metadata)) {
                        Properties part = readProperties(input);
                        int number = Integer.parseInt(part.getProperty("part"));
                        if (!set.equals(part.getProperty("set")) || number < 1 || number > expectedCount
                                || parts.put(number, path) != null) {
                            throw new IOException("Install all APKs from the same converter output.");
                        }
                    }
                }
            }
        }
        if (parts.size() != expectedCount) {
            throw new IOException("Game data is missing. Install RewritePlus.apk and all " + expectedCount
                    + " asset APKs together.");
        }
        return parts;
    }

    private void publishProgress(long copied, long total) {
        int progress = (int) (1000 * copied / total);
        runOnUiThread(() -> {
            if (isFinishing() || isDestroyed()) return;
            bar.setProgress(progress);
            status.setText(String.format(Locale.ROOT, "Preparing Rewrite+ game files (%d%%)", progress / 10));
        });
    }

    private static Properties readProperties(InputStream input) throws IOException {
        Properties properties = new Properties();
        properties.load(input);
        return properties;
    }

    private static String hex(byte[] bytes) {
        StringBuilder result = new StringBuilder(bytes.length * 2);
        for (byte value : bytes) {
            result.append(Character.forDigit((value & 255) >> 4, 16));
            result.append(Character.forDigit(value & 15, 16));
        }
        return result.toString();
    }
}
