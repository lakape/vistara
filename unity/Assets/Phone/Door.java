package org.vistara.app;

import android.app.Activity;
import android.content.Intent;
import android.database.Cursor;
import android.graphics.Bitmap;
import android.graphics.ImageDecoder;
import android.net.Uri;
import android.os.Bundle;
import android.provider.OpenableColumns;
import android.widget.ProgressBar;
import java.io.File;
import java.io.FileInputStream;
import java.io.FileOutputStream;
import java.io.IOException;
import java.io.InputStream;
import java.io.OutputStream;
import java.util.ArrayList;
import java.util.List;

/** Copies files that another app shares or that the user chooses to a folder of Vistara, where Inbox.cs finds them. */
public final class Door extends Activity {
    private static final long MOST_BYTES = 256L << 20;
    private static final int MOST_FILES = 50, LARGEST = 2048;

    private String purpose = "share";

    @Override
    protected void onCreate(Bundle state) {
        super.onCreate(state);
        setContentView(new ProgressBar(this));
        Intent asked = getIntent();
        boolean isShared = Intent.ACTION_SEND.equals(asked.getAction()) || Intent.ACTION_SEND_MULTIPLE.equals(asked.getAction());
        if (!isShared)
            purpose = "cover".equals(asked.getStringExtra("purpose")) ? "cover" : "piece";
        // The system can have ended the app while the dialog was open. The answer still comes.
        if (state != null)
            return;
        if (isShared) {
            take(filesOf(asked));
            return;
        }
        Intent choose = new Intent(Intent.ACTION_OPEN_DOCUMENT).addCategory(Intent.CATEGORY_OPENABLE);
        // Most apps do not know the type of a 3D file.
        choose.setType(purpose.equals("cover") ? "image/*" : "*/*");
        startActivityForResult(choose, 1);
    }

    @Override
    protected void onActivityResult(int request, int result, Intent data) {
        super.onActivityResult(request, result, data);
        if (result == RESULT_OK && data != null)
            take(filesOf(data));
        else
            finish();
    }

    private static List<Uri> filesOf(Intent from) {
        List<Uri> all = new ArrayList<>();
        if (from.getData() != null)
            all.add(from.getData());
        else if (Intent.ACTION_SEND_MULTIPLE.equals(from.getAction())) {
            List<Uri> several = from.getParcelableArrayListExtra(Intent.EXTRA_STREAM);
            if (several != null)
                all.addAll(several.subList(0, Math.min(several.size(), MOST_FILES)));
        } else if (from.getParcelableExtra(Intent.EXTRA_STREAM) instanceof Uri)
            all.add((Uri) from.getParcelableExtra(Intent.EXTRA_STREAM));
        return all;
    }

    private void take(List<Uri> files) {
        new Thread(() -> {
            String name = System.currentTimeMillis() + "-" + purpose;
            File inbox = new File(getFilesDir(), "inbox"), part = new File(inbox, name + ".part");
            part.mkdirs();
            for (Uri file : files)
                try {
                    copy(file, part);
                } catch (IOException | RuntimeException e) {
                    try {
                        new File(part, part.list().length + ".unknown").createNewFile();
                    } catch (IOException full) {
                        break;
                    }
                }
            part.renameTo(new File(inbox, name));
            runOnUiThread(() -> {
                if (purpose.equals("share"))
                    startActivity(getPackageManager().getLaunchIntentForPackage(getPackageName()));
                finish();
            });
        }).start();
    }

    private void copy(Uri file, File into) throws IOException {
        // Another app must not have Vistara read its own files for it.
        if (!"content".equals(file.getScheme()) || String.valueOf(file.getAuthority()).startsWith(getPackageName()))
            throw new IOException("Not a file of another app.");
        File raw = new File(into, "raw");
        try {
            try (InputStream from = getContentResolver().openInputStream(file); OutputStream to = new FileOutputStream(raw)) {
                if (from == null)
                    throw new IOException("Nothing is there.");
                byte[] buffer = new byte[1 << 16];
                long all = 0;
                for (int read; (read = from.read(buffer)) > 0; to.write(buffer, 0, read))
                    if ((all += read) > MOST_BYTES)
                        throw new IOException("Too large.");
            }
            String name = nameOf(file);
            if (isModel(raw)) {
                if (!raw.renameTo(free(into, name, ".glb")))
                    throw new IOException("Cannot be kept.");
                return;
            }
            // Upright, not too large, and without the place where it was taken.
            Bitmap picture = ImageDecoder.decodeBitmap(ImageDecoder.createSource(raw), (decoder, info, source) -> {
                decoder.setAllocator(ImageDecoder.ALLOCATOR_SOFTWARE);
                int width = info.getSize().getWidth(), height = info.getSize().getHeight();
                float by = Math.min(1, LARGEST / (float) Math.max(width, height));
                decoder.setTargetSize(Math.max(1, Math.round(width * by)), Math.max(1, Math.round(height * by)));
            });
            boolean isClear = picture.hasAlpha();
            try (OutputStream to = new FileOutputStream(free(into, name, isClear ? ".png" : ".jpg"))) {
                picture.compress(isClear ? Bitmap.CompressFormat.PNG : Bitmap.CompressFormat.JPEG, 92, to);
            }
        } finally {
            raw.delete();
        }
    }

    private static boolean isModel(File file) throws IOException {
        try (InputStream from = new FileInputStream(file)) {
            return from.read() == 'g' && from.read() == 'l' && from.read() == 'T' && from.read() == 'F';
        }
    }

    /** What the other app calls it, without anything that could lead out of the folder. */
    private String nameOf(Uri file) {
        String name = null;
        try (Cursor about = getContentResolver().query(file, new String[] {OpenableColumns.DISPLAY_NAME}, null, null, null)) {
            if (about != null && about.moveToFirst())
                name = about.getString(0);
        } catch (RuntimeException e) {
            // Then it has no name.
        }
        name = String.valueOf(name == null ? "" : name).replaceAll("\\.[A-Za-z0-9]{1,5}$", "").replaceAll("[^\\p{L}\\p{N} _-]", " ").trim();
        return name.isEmpty() ? "1" : name.substring(0, Math.min(60, name.length()));
    }

    private static File free(File into, String name, String type) {
        File file = new File(into, name + type);
        for (int i = 2; file.exists(); i++)
            file = new File(into, name + " " + i + type);
        return file;
    }
}
