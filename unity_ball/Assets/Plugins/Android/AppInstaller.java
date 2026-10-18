package org.cellgarden.offline.update;

import android.app.Activity;
import android.content.ClipData;
import android.content.Intent;
import android.content.pm.PackageInfo;
import android.content.pm.PackageManager;
import android.content.pm.Signature;
import android.net.Uri;
import android.os.Build;
import android.provider.Settings;
import java.io.File;
import java.util.HashSet;
import java.util.Set;

public final class AppInstaller {
    private AppInstaller() {}
    public static int versionCode(Activity activity) throws Exception {
        return (int) code(activity.getPackageManager().getPackageInfo(activity.getPackageName(), 0));
    }
    public static String cacheDirectory(Activity activity) {
        return new File(activity.getCacheDir(), "ball-updates").getAbsolutePath();
    }
    private static long code(PackageInfo info) {
        return Build.VERSION.SDK_INT >= 28 ? info.getLongVersionCode() : info.versionCode;
    }
    private static Set<Signature> signers(PackageInfo info) {
        Signature[] signatures = Build.VERSION.SDK_INT >= 28 && info.signingInfo != null
            ? info.signingInfo.getApkContentsSigners() : info.signatures;
        Set<Signature> result = new HashSet<>();
        if (signatures != null) for (Signature signature : signatures) result.add(signature);
        return result;
    }
    public static String install(Activity activity, String path, int expectedCode) {
        try {
            File file = new File(path).getCanonicalFile();
            File directory = new File(cacheDirectory(activity)).getCanonicalFile();
            if (!directory.equals(file.getParentFile()) || !file.getName().equals("ball-update-" + expectedCode + ".apk"))
                return "invalid_file";
            PackageManager pm = activity.getPackageManager();
            int flags = Build.VERSION.SDK_INT >= 28 ? PackageManager.GET_SIGNING_CERTIFICATES : PackageManager.GET_SIGNATURES;
            PackageInfo candidate = pm.getPackageArchiveInfo(file.getAbsolutePath(), flags);
            PackageInfo installed = pm.getPackageInfo(activity.getPackageName(), flags);
            if (candidate == null || !activity.getPackageName().equals(candidate.packageName) ||
                code(candidate) != expectedCode || code(candidate) <= code(installed)) return "invalid_package";
            Set<Signature> current = signers(installed);
            if (current.isEmpty() || !current.equals(signers(candidate))) return "invalid_signer";
            if (Build.VERSION.SDK_INT >= 26 && !pm.canRequestPackageInstalls()) {
                activity.startActivity(new Intent(Settings.ACTION_MANAGE_UNKNOWN_APP_SOURCES,
                    Uri.parse("package:" + activity.getPackageName())));
                return "permission";
            }
            Uri uri = Uri.parse("content://" + activity.getPackageName() + ".updates/apk/" + file.getName());
            Intent intent = new Intent(Intent.ACTION_VIEW);
            intent.setDataAndType(uri, "application/vnd.android.package-archive");
            intent.setClipData(ClipData.newRawUri("Ball update", uri));
            intent.addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION);
            activity.startActivity(intent);
            return "started";
        } catch (Exception ignored) { return "install_failed"; }
    }
}
