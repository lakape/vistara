package org.vistara.app;

import android.content.ContentProvider;
import android.content.ContentValues;
import android.database.Cursor;
import android.database.MatrixCursor;
import android.net.Uri;
import android.os.ParcelFileDescriptor;
import android.provider.OpenableColumns;
import java.io.File;
import java.io.FileNotFoundException;

/** Read-only provider for 3D print files that Vistara shares with other apps from its cache/export folder. */
public final class ExportProvider extends ContentProvider {
    @Override
    public boolean onCreate() {
        return true;
    }

    @Override
    public Cursor query(Uri uri, String[] projection, String selection, String[] selectionArgs, String sortOrder) {
        File file = resolve(uri);
        if (file == null || !file.isFile())
            return null;
        String[] columns = projection != null && projection.length > 0
            ? projection
            : new String[] {OpenableColumns.DISPLAY_NAME, OpenableColumns.SIZE};
        MatrixCursor cursor = new MatrixCursor(columns, 1);
        Object[] row = new Object[columns.length];
        for (int i = 0; i < columns.length; i++) {
            if (OpenableColumns.DISPLAY_NAME.equals(columns[i]))
                row[i] = file.getName();
            else if (OpenableColumns.SIZE.equals(columns[i]))
                row[i] = file.length();
        }
        cursor.addRow(row);
        return cursor;
    }

    @Override
    public String getType(Uri uri) {
        String name = uri != null ? uri.getLastPathSegment() : null;
        if (name != null && name.endsWith(".3mf"))
            return "model/3mf";
        if (name != null && name.endsWith(".stl"))
            return "model/stl";
        return "application/octet-stream";
    }

    @Override
    public ParcelFileDescriptor openFile(Uri uri, String mode) throws FileNotFoundException {
        if (!"r".equals(mode))
            throw new SecurityException("Read-only provider.");
        File file = resolve(uri);
        if (file == null || !file.isFile())
            throw new FileNotFoundException("Export not found.");
        return ParcelFileDescriptor.open(file, ParcelFileDescriptor.MODE_READ_ONLY);
    }

    @Override
    public Uri insert(Uri uri, ContentValues values) {
        throw new UnsupportedOperationException();
    }

    @Override
    public int delete(Uri uri, String selection, String[] selectionArgs) {
        throw new UnsupportedOperationException();
    }

    @Override
    public int update(Uri uri, ContentValues values, String selection, String[] selectionArgs) {
        throw new UnsupportedOperationException();
    }

    private File resolve(Uri uri) {
        if (uri == null || getContext() == null)
            return null;
        String segment = uri.getLastPathSegment();
        if (segment == null || segment.isEmpty() || segment.contains("/") || segment.contains("\\") || segment.contains(".."))
            return null;
        File folder = new File(getContext().getCacheDir(), "export");
        return new File(folder, segment);
    }
}
