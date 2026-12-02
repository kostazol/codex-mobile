package dev.codex.mobile;

import android.app.Activity;
import android.content.Intent;
import android.content.pm.PackageManager;
import android.net.Uri;
import android.os.Bundle;
import android.os.Process;
import android.os.Build;
import android.view.WindowInsets;
import android.widget.Button;
import android.widget.LinearLayout;
import android.widget.TextView;
import java.io.ByteArrayOutputStream;
import java.io.InputStream;
import java.nio.charset.StandardCharsets;

/** Test APK only: a distinct UID exercises the real FileProvider read grant. */
public final class MessageAttachmentReaderActivity extends Activity {
    @Override public void onCreate(Bundle saved) {
        super.onCreate(saved);
        LinearLayout layout = new LinearLayout(this); layout.setOrientation(LinearLayout.VERTICAL);
        int padding = Math.round(16 * getResources().getDisplayMetrics().density);
        layout.setPadding(padding, padding, padding, padding);
        layout.setOnApplyWindowInsetsListener((view, insets) -> {
            if (Build.VERSION.SDK_INT >= 30) {
                android.graphics.Insets bars = insets.getInsets(WindowInsets.Type.systemBars());
                view.setPadding(padding + bars.left, padding + bars.top, padding + bars.right, padding + bars.bottom);
            } else view.setPadding(padding + insets.getSystemWindowInsetLeft(), padding + insets.getSystemWindowInsetTop(), padding + insets.getSystemWindowInsetRight(), padding + insets.getSystemWindowInsetBottom());
            return insets;
        });
        TextView result = new TextView(this); result.setTextSize(20); layout.addView(result);
        try {
            if ("verify-closed".equals(getIntent().getStringExtra("mode"))) {
                String previous = getPreferences(MODE_PRIVATE).getString("lastUri", null);
                if (previous == null) throw new IllegalStateException("No attachment was opened");
                Uri uri = Uri.parse(previous);
                boolean denied = checkUriPermission(uri, Process.myPid(), Process.myUid(), Intent.FLAG_GRANT_READ_URI_PERMISSION) == PackageManager.PERMISSION_DENIED;
                result.setText(denied ? "Read permission revoked" : "ERROR: read permission remains");
            } else {
                Uri uri = getIntent().getData();
                if (uri == null || !"content".equals(uri.getScheme())) throw new IllegalStateException("Expected a content URI");
                String previous = getPreferences(MODE_PRIVATE).getString("lastUri", null);
                if (uri.toString().equals(previous)) throw new IllegalStateException("An export URI was reused");
                getPreferences(MODE_PRIVATE).edit().putString("lastUri", uri.toString()).commit();
                ByteArrayOutputStream out = new ByteArrayOutputStream();
                try (InputStream input = getContentResolver().openInputStream(uri)) {
                    if (input == null) throw new IllegalStateException("No file stream");
                    byte[] buffer = new byte[4096]; int count;
                    while ((count = input.read(buffer)) >= 0) {
                        if (out.size() + count > 8 * 1024 * 1024) throw new IllegalStateException("Export exceeded the byte limit");
                        out.write(buffer, 0, count);
                    }
                }
                boolean writeDenied = checkUriPermission(uri, Process.myPid(), Process.myUid(), Intent.FLAG_GRANT_WRITE_URI_PERMISSION) == PackageManager.PERMISSION_DENIED;
                result.setText((writeDenied ? "Read-only attachment opened\n" : "ERROR: write grant\n") + new String(out.toByteArray(), StandardCharsets.UTF_8) + "\nUnique export URI");
            }
        } catch (Exception error) { result.setText("ERROR: " + error.getClass().getSimpleName() + ": " + error.getMessage()); }
        Button close = new Button(this); close.setAllCaps(false); close.setText("Return to conversation"); close.setOnClickListener(view -> finish()); layout.addView(close);
        setContentView(layout); layout.requestApplyInsets();
    }
}
