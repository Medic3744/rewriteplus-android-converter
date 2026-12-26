package com.chino.siglus;

import android.app.Activity;
import android.content.Intent;
import android.os.Bundle;
import android.content.res.AssetFileDescriptor;
import java.io.BufferedReader;
import java.io.DataOutputStream;
import java.io.InputStreamReader;
import java.io.RandomAccessFile;
import java.util.Base64;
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
        if (!"2".equals(info.getProperty("format"))) throw new IOException("Unrecognized game data format.");
        String id = info.getProperty("id", "");
        int count = Integer.parseInt(info.getProperty("splits"));
        int expectedFiles = Integer.parseInt(info.getProperty("files"));
        long expectedBytes = Long.parseLong(info.getProperty("bytes"));
        Map<Integer, String> splitFiles = findSplits(count, info.getProperty("set", ""));

        File game = new File(getNoBackupFilesDir(), "rewrite-game").getCanonicalFile();
        File ready = new File(game, ".direct-id");
        String generation = id + "\n" + String.join("\n", splitFiles.values());
        if (ready.isFile() && generation.equals(new String(Files.readAllBytes(ready.toPath()), StandardCharsets.UTF_8))
                && new File(game, "Scene.pck").isFile() && new File(game, "Gameexe.dat").isFile()) {
            return game;
        }
        Files.createDirectories(game.toPath());
        Files.deleteIfExists(ready.toPath());
        // A downgrade must never mistake range descriptors for fully extracted files.
        Files.deleteIfExists(new File(game,".payload-id").toPath());
        File temporary = new File(game, ".unpacking");
        byte[] buffer = new byte[256 * 1024];
        Set<String> names = new HashSet<>();
        long total = 0, direct = 0;
        for (Map.Entry<Integer,String> part : splitFiles.entrySet()) {
            String split = part.getValue();
            String pack = String.format(Locale.ROOT,"rewrite/payload%02d.bin",part.getKey());
            try (ZipFile zip = new ZipFile(split);
                 AssetFileDescriptor fd = getAssets().openFd(pack);
                 RandomAccessFile data = new RandomAccessFile(split,"r");
                 BufferedReader index = new BufferedReader(new InputStreamReader(
                     zip.getInputStream(zip.getEntry("assets/rewrite/index.tsv")),StandardCharsets.UTF_8))) {
                ZipEntry entry = zip.getEntry("assets/"+pack);
                if (entry == null || entry.getMethod()!=ZipEntry.STORED || entry.getSize()!=fd.getLength()
                        || Os.fstat(fd.getFileDescriptor()).st_ino != Os.stat(split).st_ino)
                    throw new IOException("Cannot open installed asset pack " + pack);
                long offset = fd.getStartOffset(), remaining = fd.getLength();
                if (offset<0 || remaining<0 || offset>data.length()-remaining)
                    throw new IOException("Invalid APK range");
                String line;
                while ((line=index.readLine())!=null) {
                    int tab=line.indexOf('\t');
                    long size=Long.parseLong(line.substring(0,tab));
                    String relative=new String(Base64.getDecoder().decode(line.substring(tab+1)),StandardCharsets.UTF_8);
                    File target=new File(game,relative).getCanonicalFile();
                    if (size<0 || size>remaining || !target.toPath().startsWith(game.toPath()) ||
                            target.equals(game) || !names.add(relative) || !target.equals(new File(game,relative)))
                        throw new IOException("Invalid game asset " + relative);
                    Files.createDirectories(target.getParentFile().toPath());
                    try (DataOutputStream out=new DataOutputStream(new FileOutputStream(temporary))) {
                        if (relative.toLowerCase(Locale.ROOT).matches(".+\\.(g00|omv|ovk|ogg|nwa)")) {
                            out.writeBytes("RWAPK02\n");
                            out.writeLong(offset);
                            out.writeLong(size);
                            out.write(split.getBytes(StandardCharsets.UTF_8));
                            direct+=size;
                        } else {
                            data.seek(offset);
                            for(long left=size;left>0;) {
                                int n=(int)Math.min(left,buffer.length);
                                data.readFully(buffer,0,n);
                                out.write(buffer,0,n);
                                left-=n;
                            }
                        }
                    }
                    Os.rename(temporary.getPath(),target.getPath());
                    total+=size;
                    remaining-=size;
                    offset+=size;
                    if (names.size()%100==0) publishProgress(names.size(),expectedFiles);
                }
                if (remaining!=0) throw new IOException("Incomplete asset index");
            }
        }
        if (total!=expectedBytes || names.size()!=expectedFiles)
            throw new IOException("Incomplete APK set. Reinstall all parts.");
        android.util.Log.i("RewritePlus","Direct APK bytes="+direct+" extracted="+(total-direct)+" files="+names.size());
        Files.write(temporary.toPath(),generation.getBytes(StandardCharsets.UTF_8));
        Os.rename(temporary.getPath(),ready.getPath());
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
            status.setText(String.format(Locale.ROOT, "Indexing Rewrite+ assets (%d%%)", progress / 10));
        });
    }

    private static Properties readProperties(InputStream input) throws IOException {
        Properties properties = new Properties();
        properties.load(input);
        return properties;
    }

}
