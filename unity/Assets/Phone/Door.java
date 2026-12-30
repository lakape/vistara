package org.vistara.app;

import android.app.Activity;
import android.content.ClipData;
import android.content.Intent;
import android.database.Cursor;
import android.graphics.Bitmap;
import android.graphics.BitmapFactory;
import android.graphics.ImageDecoder;
import android.media.ExifInterface;
import android.net.Uri;
import android.os.Build;
import android.os.Bundle;
import android.provider.MediaStore;
import android.provider.OpenableColumns;
import android.view.WindowInsets;
import android.widget.ProgressBar;
import java.io.ByteArrayOutputStream;
import java.io.File;
import java.io.FileInputStream;
import java.io.FileOutputStream;
import java.io.IOException;
import java.io.InputStream;
import java.io.OutputStream;
import java.nio.charset.StandardCharsets;
import java.util.ArrayList;
import java.util.Arrays;
import java.util.List;
import java.util.Locale;

/** Copies files that another app shares or that the user chooses to a folder of Vistara, where Inbox.cs finds them. */
public final class Door extends Activity {
    private static final long MOST_BYTES = 256L << 20;
    /** So many pictures at once are no furniture. */
    private static final int MANY = 10, MOST_FILES = 500, LARGEST = 2048, LARGEST_PHOTO = 4096;

    private String purpose = "share";

    @Override
    protected void onCreate(Bundle state) {
        super.onCreate(state);
        setContentView(new ProgressBar(this));
        Intent asked = getIntent();
        boolean isShared = Intent.ACTION_SEND.equals(asked.getAction()) || Intent.ACTION_SEND_MULTIPLE.equals(asked.getAction());
        if (!isShared)
            purpose = Arrays.asList("cover", "photos").contains(asked.getStringExtra("purpose")) ? asked.getStringExtra("purpose") : "piece";
        // The system can have ended the app while the dialog was open. The answer still comes.
        if (state != null)
            return;
        if (isShared) {
            List<Uri> files = filesOf(asked);
            if (files.size() >= MANY && String.valueOf(asked.getType()).startsWith("image/"))
                purpose = "photos";
            // A browser shares the link of the page.
            CharSequence text = asked.getCharSequenceExtra(Intent.EXTRA_TEXT);
            take(files, files.isEmpty() && text != null ? text.toString() : null);
            return;
        }
        Intent choose;
        if (purpose.equals("photos") && Build.VERSION.SDK_INT >= 33)
            choose = new Intent(MediaStore.ACTION_PICK_IMAGES).setType("image/*").putExtra(MediaStore.EXTRA_PICK_IMAGES_MAX, Math.min(MOST_FILES, MediaStore.getPickImagesMaxLimit()));
        else
            choose = new Intent(Intent.ACTION_OPEN_DOCUMENT).addCategory(Intent.CATEGORY_OPENABLE)
                // Most apps do not know the type of a 3D file.
                .setType(purpose.equals("piece") ? "*/*" : "image/*").putExtra(Intent.EXTRA_ALLOW_MULTIPLE, purpose.equals("photos"));
        startActivityForResult(choose, 1);
    }

    @Override
    protected void onActivityResult(int request, int result, Intent data) {
        super.onActivityResult(request, result, data);
        if (result == RESULT_OK && data != null)
            take(filesOf(data), null);
        else
            finish();
    }

    /** Opens the Android share sheet for a 3D print file. Copies into internal cache/export so ExportProvider can serve it. */
    static boolean share(Activity app, String path, String mime) {
        try {
            File source = new File(path);
            if (!source.isFile())
                return false;
            String name = source.getName();
            if (name.isEmpty() || name.contains("/") || name.contains("\\") || name.contains(".."))
                return false;
            File folder = new File(app.getCacheDir(), "export");
            folder.mkdirs();
            File[] old = folder.listFiles();
            if (old != null)
                for (File f : old)
                    if (!f.getName().equals(name))
                        f.delete();
            File target = new File(folder, name);
            if (!source.getCanonicalPath().equals(target.getCanonicalPath())) {
                try (InputStream from = new FileInputStream(source); OutputStream to = new FileOutputStream(target)) {
                    byte[] buffer = new byte[1 << 16];
                    for (int read; (read = from.read(buffer)) > 0; to.write(buffer, 0, read)) { }
                }
            }
            Uri uri = Uri.parse("content://" + app.getPackageName() + ".export/" + Uri.encode(name));
            String type = mime != null && !mime.isEmpty() ? mime : "application/octet-stream";
            Intent send = new Intent(Intent.ACTION_SEND)
                .setType(type)
                .putExtra(Intent.EXTRA_STREAM, uri)
                .addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION);
            send.setClipData(ClipData.newRawUri(name, uri));
            app.startActivity(Intent.createChooser(send, name));
            return true;
        } catch (IOException | RuntimeException e) {
            return false;
        }
    }

    /** So many pixels of the screen lie under the keyboard. */
    static int underKeyboard(Activity app) {
        WindowInsets insets = app.getWindow().getDecorView().getRootWindowInsets();
        if (insets == null)
            return 0;
        if (Build.VERSION.SDK_INT >= 30)
            return insets.getInsets(WindowInsets.Type.ime()).bottom;
        // More than a bar with buttons.
        int all = insets.getSystemWindowInsetBottom(), bar = insets.getStableInsetBottom();
        return all > bar ? all : 0;
    }

    private static List<Uri> filesOf(Intent from) {
        List<Uri> all = new ArrayList<>();
        ClipData several = from.getClipData();
        if (several != null && several.getItemCount() > 1)
            for (int i = 0; i < Math.min(several.getItemCount(), MOST_FILES); i++)
                all.add(several.getItemAt(i).getUri());
        else if (from.getData() != null)
            all.add(from.getData());
        else if (Intent.ACTION_SEND_MULTIPLE.equals(from.getAction())) {
            List<Uri> streams = from.getParcelableArrayListExtra(Intent.EXTRA_STREAM);
            if (streams != null)
                all.addAll(streams.subList(0, Math.min(streams.size(), MOST_FILES)));
        } else if (from.getParcelableExtra(Intent.EXTRA_STREAM) instanceof Uri)
            all.add((Uri) from.getParcelableExtra(Intent.EXTRA_STREAM));
        return all;
    }

    private void take(List<Uri> files, String link) {
        boolean opensApp = getIntent().getAction() != null && getIntent().getAction().startsWith(Intent.ACTION_SEND);
        new Thread(() -> {
            String name = System.currentTimeMillis() + "-" + purpose;
            File inbox = new File(getFilesDir(), "inbox"), part = new File(inbox, name + ".part");
            part.mkdirs();
            if (link != null) {
                try (OutputStream to = new FileOutputStream(new File(part, "1.link"))) {
                    to.write(link.substring(0, Math.min(link.length(), 8192)).getBytes(StandardCharsets.UTF_8));
                } catch (IOException e) {
                    // Then nothing arrives.
                }
            }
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
                if (opensApp)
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
            if (purpose.equals("photos")) {
                keepPhoto(raw, into);
                return;
            }
            String name = nameOf(file);
            if (isModel(raw)) {
                if (!raw.renameTo(free(into, name, ".glb")))
                    throw new IOException("Cannot be kept.");
                return;
            }
            // Not too large, and without the place where it was taken.
            Bitmap picture = decode(raw, LARGEST);
            boolean isClear = picture.hasAlpha();
            try (OutputStream to = new FileOutputStream(free(into, name, isClear ? ".png" : ".jpg"))) {
                picture.compress(isClear ? Bitmap.CompressFormat.PNG : Bitmap.CompressFormat.JPEG, 92, to);
            }
        } finally {
            raw.delete();
        }
    }

    /** The picture of a model as a PNG, which Unity can read. Null if it cannot be read or is far too large. */
    static byte[] fromWebP(byte[] picture) {
        BitmapFactory.Options size = new BitmapFactory.Options();
        size.inJustDecodeBounds = true;
        BitmapFactory.decodeByteArray(picture, 0, picture.length, size);
        if (size.outWidth <= 0 || (long) size.outWidth * size.outHeight > 1 << 26)
            return null;
        // Larger pictures than this are made smaller anyway.
        size.inSampleSize = Math.max(1, Integer.highestOneBit(Math.max(size.outWidth, size.outHeight) / 1024));
        size.inJustDecodeBounds = false;
        Bitmap read = BitmapFactory.decodeByteArray(picture, 0, picture.length, size);
        if (read == null)
            return null;
        ByteArrayOutputStream png = new ByteArrayOutputStream();
        read.compress(Bitmap.CompressFormat.PNG, 100, png);
        return png.toByteArray();
    }

    /** The program that finds out where a photo was taken needs its size and what the camera wrote about its lens. */
    private static void keepPhoto(File raw, File into) throws IOException {
        ExifInterface about = new ExifInterface(raw.getPath());
        String time = String.valueOf(about.getAttribute(ExifInterface.TAG_DATETIME_ORIGINAL)).replaceAll("[^0-9]", "");
        // In the order in which they were taken.
        File photo = free(into, (time.length() == 14 ? time : "0") + "-", ".jpg");
        if (isJpeg(raw)) {
            if (!raw.renameTo(photo))
                throw new IOException("Cannot be kept.");
            return;
        }
        Bitmap picture = decode(raw, LARGEST_PHOTO);
        try (OutputStream to = new FileOutputStream(photo)) {
            picture.compress(Bitmap.CompressFormat.JPEG, 95, to);
        }
        ExifInterface kept = new ExifInterface(photo.getPath());
        for (String tag : new String[] {ExifInterface.TAG_MAKE, ExifInterface.TAG_MODEL, ExifInterface.TAG_FOCAL_LENGTH, ExifInterface.TAG_FOCAL_LENGTH_IN_35MM_FILM})
            if (about.getAttribute(tag) != null)
                kept.setAttribute(tag, about.getAttribute(tag));
        kept.saveAttributes();
    }

    /** Upright. */
    private static Bitmap decode(File file, int largest) throws IOException {
        return ImageDecoder.decodeBitmap(ImageDecoder.createSource(file), (decoder, info, source) -> {
            decoder.setAllocator(ImageDecoder.ALLOCATOR_SOFTWARE);
            int width = info.getSize().getWidth(), height = info.getSize().getHeight();
            float by = Math.min(1, largest / (float) Math.max(width, height));
            decoder.setTargetSize(Math.max(1, Math.round(width * by)), Math.max(1, Math.round(height * by)));
        });
    }

    private static boolean isJpeg(File file) throws IOException {
        try (InputStream from = new FileInputStream(file)) {
            return from.read() == 0xFF && from.read() == 0xD8;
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
        // The names of photos have no blanks, and stay in order.
        boolean isPhoto = name.endsWith("-");
        File file = new File(into, name + (isPhoto ? "001" : "") + type);
        for (int i = 2; file.exists(); i++)
            file = new File(into, name + (isPhoto ? String.format(Locale.ROOT, "%03d", i) : " " + i) + type);
        return file;
    }
}
