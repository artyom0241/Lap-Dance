package io.github.artyom0241.lapdance;

import android.app.ActivityOptions;
import android.app.PendingIntent;
import android.content.Context;
import android.content.Intent;
import android.content.pm.PackageInfo;
import android.content.pm.PackageInstaller;
import android.content.pm.PackageManager;
import android.os.Build;
import android.os.SystemClock;

import java.io.File;
import java.io.FileInputStream;
import java.io.FileOutputStream;
import java.io.IOException;
import java.io.InputStream;
import java.io.OutputStream;
import java.net.HttpURLConnection;
import java.net.URL;
import java.util.function.IntConsumer;

final class AndroidUpdater {
    static final String RESULT="io.github.artyom0241.lapdance.UPDATE_RESULT";
    static final String JOB="installSession";
    private static final int MAX_BYTES=96*1024*1024;

    static void install(Context app,ReleaseCheck release,IntConsumer progress,IntConsumer prepared)
            throws IOException,PackageManager.NameNotFoundException {
        File apk=File.createTempFile("lapdance-update-",".apk",app.getCacheDir());
        PackageInstaller installer=app.getPackageManager().getPackageInstaller();
        int id=-1;
        boolean committed=false;
        try {
            download(release.url,apk,progress);
            PackageManager manager=app.getPackageManager();
            PackageInfo installed=manager.getPackageInfo(app.getPackageName(),0);
            PackageInfo incoming=manager.getPackageArchiveInfo(apk.getPath(),0);
            if (incoming==null || !app.getPackageName().equals(incoming.packageName) ||
                !release.version.equals(incoming.versionName) || versionCode(incoming)<=versionCode(installed))
                throw new IOException("The APK does not match the Lap Dance update");
            PackageInstaller.SessionParams options=new PackageInstaller.SessionParams(PackageInstaller.SessionParams.MODE_FULL_INSTALL);
            options.setAppPackageName(app.getPackageName());
            options.setSize(apk.length());
            if (Build.VERSION.SDK_INT>=31)
                options.setRequireUserAction(PackageInstaller.SessionParams.USER_ACTION_NOT_REQUIRED);
            id=installer.createSession(options);
            try (PackageInstaller.Session session=installer.openSession(id)) {
                try (InputStream in=new FileInputStream(apk); OutputStream out=session.openWrite("base.apk",0,apk.length())) {
                    copy(in,out,apk.length(),null);
                    session.fsync(out);
                }
                Intent result=new Intent(app,UpdateInstallActivity.class).setAction(RESULT).putExtra(JOB,id);
                int flags=PendingIntent.FLAG_UPDATE_CURRENT;
                if (Build.VERSION.SDK_INT>=31) flags|=PendingIntent.FLAG_MUTABLE;
                ActivityOptions launch=ActivityOptions.makeBasic();
                if (Build.VERSION.SDK_INT>=35)
                    launch.setPendingIntentCreatorBackgroundActivityStartMode(ActivityOptions.MODE_BACKGROUND_ACTIVITY_START_ALLOWED);
                PendingIntent callback=PendingIntent.getActivity(app,id,result,flags,launch.toBundle());
                prepared.accept(id);
                session.commit(callback.getIntentSender());
                committed=true;
            }
        } finally {
            apk.delete();
            if (id>=0 && !committed) {
                try { installer.abandonSession(id); }
                catch (SecurityException | IllegalStateException ignored) { }
            }
        }
    }

    private static long versionCode(PackageInfo info) {
        return Build.VERSION.SDK_INT>=28 ? info.getLongVersionCode() : info.versionCode;
    }

    private static void download(String path,File apk,IntConsumer progress) throws IOException {
        URL url=new URL(path);
        for (int i=0;i<5;i++) {
            String host=url.getHost();
            if (!"https".equals(url.getProtocol()) || url.getUserInfo()!=null || (url.getPort()!=-1 && url.getPort()!=443) ||
                (!"github.com".equals(host) && !"release-assets.githubusercontent.com".equals(host) &&
                 !"objects.githubusercontent.com".equals(host)))
                throw new IOException("Unexpected GitHub download host");
            HttpURLConnection conn=(HttpURLConnection)url.openConnection();
            try {
                conn.setInstanceFollowRedirects(false);
                conn.setConnectTimeout(15000); conn.setReadTimeout(15000);
                conn.setRequestProperty("User-Agent","LapDance-Android");
                conn.setRequestProperty("Accept-Encoding","identity");
                int status=conn.getResponseCode();
                if (status==HttpURLConnection.HTTP_OK) {
                    try (InputStream in=conn.getInputStream(); OutputStream out=new FileOutputStream(apk)) {
                        copy(in,out,conn.getContentLengthLong(),progress);
                    }
                    return;
                }
                String location=conn.getHeaderField("Location");
                if (status<300 || status>=400 || location==null || location.isEmpty()) throw new IOException("GitHub did not return the APK");
                url=new URL(url,location);
            } finally { conn.disconnect(); }
        }
        throw new IOException("Too many redirects");
    }

    private static void copy(InputStream in,OutputStream out,long length,IntConsumer progress) throws IOException {
        if (length>MAX_BYTES) throw new IOException("The APK is too large");
        byte[] buffer=new byte[65536];
        int count,total=0,previous=-1;
        long deadline=SystemClock.elapsedRealtime()+120000;
        while ((count=in.read(buffer))!=-1) {
            total+=count;
            if (total>MAX_BYTES || SystemClock.elapsedRealtime()>deadline) throw new IOException("APK transfer exceeded its limits");
            out.write(buffer,0,count);
            if (progress==null || length<1) continue;
            int percent=(int)Math.min(100,total*100L/length);
            if (percent!=previous) { previous=percent; progress.accept(percent); }
        }
        if (total==0 || (length>=0 && total!=length)) throw new IOException("APK transfer was incomplete");
    }
}
