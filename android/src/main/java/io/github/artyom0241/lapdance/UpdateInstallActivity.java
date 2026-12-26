package io.github.artyom0241.lapdance;

import android.app.Activity;
import android.content.ActivityNotFoundException;
import android.content.Intent;
import android.content.pm.PackageInstaller;
import android.os.Build;
import android.os.Bundle;
import android.widget.Toast;

public final class UpdateInstallActivity extends Activity {
    @Override protected void onCreate(Bundle saved) {
        super.onCreate(saved);
        Intent result=getIntent();
        if (AndroidUpdater.RESULT.equals(result.getAction())) {
            int status=result.getIntExtra(PackageInstaller.EXTRA_STATUS,PackageInstaller.STATUS_FAILURE);
            if (status==PackageInstaller.STATUS_PENDING_USER_ACTION) {
                Intent confirm=Build.VERSION.SDK_INT>=33 ? result.getParcelableExtra(Intent.EXTRA_INTENT,Intent.class) :
                    result.getParcelableExtra(Intent.EXTRA_INTENT);
                try {
                    if (confirm!=null) startActivity(confirm);
                    else failed();
                } catch (ActivityNotFoundException | SecurityException unavailable) { failed(); }
            } else if (status!=PackageInstaller.STATUS_SUCCESS && status!=PackageInstaller.STATUS_FAILURE_ABORTED) {
                failed();
            }
        }
        finish();
    }

    private void failed() {
        boolean english=getSharedPreferences("lap-dance",MODE_PRIVATE).getBoolean("english",false);
        Toast.makeText(this,english ? "Android could not install the update." : "Android не смог установить обновление.",
            Toast.LENGTH_LONG).show();
    }
}
