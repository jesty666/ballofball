package org.cellgarden.offline.background;

import android.app.Activity;
import android.app.Notification;
import android.app.NotificationChannel;
import android.app.NotificationManager;
import android.app.PendingIntent;
import android.app.Service;
import android.content.Context;
import android.content.ComponentName;
import android.content.Intent;
import android.content.pm.ServiceInfo;
import android.os.Build;
import android.os.Handler;
import android.os.IBinder;
import android.os.Looper;
import android.os.PowerManager;
import android.os.SystemClock;

/** Bounded protection for an already connected match, never a sticky service. */
public final class MatchBackgroundService extends Service {
    private static final long MAXIMUM_MILLIS = 120_000L;
    private static final String CHANNEL = "ball_match_connection";
    private static final int NOTIFICATION = 0x42414c4c;
    private static final String EXTRA_GENERATION = "generation";
    private static final String EXTRA_DEADLINE = "deadline";
    private static final Object GATE = new Object();
    private static long generation;
    private static long requestedDeadline;

    private final Handler handler = new Handler(Looper.getMainLooper());
    private final Runnable expire = this::finishLease;
    private PowerManager.WakeLock wakeLock;
    private long leaseGeneration;

    /** Returns whether Android accepted the request; rejection is safe to ignore. */
    public static boolean start(Activity activity, long requestedMillis) {
        if (activity == null || activity.isFinishing() || activity.isDestroyed() || requestedMillis <= 0) return false;
        final Context context = activity.getApplicationContext();
        synchronized (GATE) {
            long now = SystemClock.elapsedRealtime();
            if (requestedDeadline > now) return true; // Do not extend a live lease.
            long next = ++generation;
            long deadline = now + Math.min(MAXIMUM_MILLIS, requestedMillis);
            requestedDeadline = deadline;
            Intent intent = new Intent(context, MatchBackgroundService.class)
                    .putExtra(EXTRA_GENERATION, next).putExtra(EXTRA_DEADLINE, deadline);
            try {
                ComponentName component = Build.VERSION.SDK_INT >= 26 ?
                        context.startForegroundService(intent) : context.startService(intent);
                if (component != null) return true;
                if (generation == next) { generation++; requestedDeadline = 0; }
                return false;
            } catch (RuntimeException denied) {
                // Includes Android 12+ background-start and permission rejection.
                if (generation == next) { generation++; requestedDeadline = 0; }
                return false;
            }
        }
    }

    public static void stop(Context context) {
        synchronized (GATE) { generation++; requestedDeadline = 0; }
        if (context == null) return;
        try { context.getApplicationContext().stopService(new Intent(context, MatchBackgroundService.class)); }
        catch (RuntimeException ignored) { /* Wake lock and service deadline remain finite. */ }
    }

    @Override public int onStartCommand(Intent intent, int flags, int startId) {
        if (intent == null) { finishLease(); return START_NOT_STICKY; }
        long token = intent.getLongExtra(EXTRA_GENERATION, -1);
        long deadline = intent.getLongExtra(EXTRA_DEADLINE, 0);
        synchronized (GATE) {
            // A foreground return may stop us before this queued intent arrives.
            if (token != generation || deadline != requestedDeadline || deadline <= SystemClock.elapsedRealtime()) {
                stopSelf(startId);
                return START_NOT_STICKY;
            }
        }
        releaseResources();
        leaseGeneration = token;
        try {
            Notification notification = createNotification();
            if (Build.VERSION.SDK_INT >= 34)
                startForeground(NOTIFICATION, notification, ServiceInfo.FOREGROUND_SERVICE_TYPE_SHORT_SERVICE);
            else startForeground(NOTIFICATION, notification);
            long remaining = Math.min(MAXIMUM_MILLIS, deadline - SystemClock.elapsedRealtime());
            if (remaining <= 0) { finishLease(); return START_NOT_STICKY; }
            PowerManager power = (PowerManager)getSystemService(Context.POWER_SERVICE);
            if (power == null) { finishLease(); return START_NOT_STICKY; }
            wakeLock = power.newWakeLock(PowerManager.PARTIAL_WAKE_LOCK, getPackageName() + ":MatchConnection");
            wakeLock.setReferenceCounted(false);
            wakeLock.acquire(remaining);
            handler.postDelayed(expire, remaining);
        } catch (RuntimeException denied) {
            finishLease();
        }
        return START_NOT_STICKY;
    }

    private Notification createNotification() {
        NotificationManager manager = (NotificationManager)getSystemService(Context.NOTIFICATION_SERVICE);
        if (Build.VERSION.SDK_INT >= 26 && manager != null) {
            NotificationChannel channel = new NotificationChannel(CHANNEL, "本局连接", NotificationManager.IMPORTANCE_LOW);
            channel.setDescription("短暂切换应用时，最多维持两分钟本局网络连接");
            channel.setSound(null, null);
            channel.enableVibration(false);
            channel.enableLights(false);
            manager.createNotificationChannel(channel);
        }
        Intent launch = getPackageManager().getLaunchIntentForPackage(getPackageName());
        if (launch == null) throw new IllegalStateException("Game launch activity unavailable");
        launch.addFlags(Intent.FLAG_ACTIVITY_CLEAR_TOP | Intent.FLAG_ACTIVITY_SINGLE_TOP);
        PendingIntent content = PendingIntent.getActivity(this, 0, launch,
                PendingIntent.FLAG_UPDATE_CURRENT | PendingIntent.FLAG_IMMUTABLE);
        Notification.Builder builder = Build.VERSION.SDK_INT >= 26 ?
                new Notification.Builder(this, CHANNEL) : new Notification.Builder(this);
        if (Build.VERSION.SDK_INT >= 31)
            builder.setForegroundServiceBehavior(Notification.FOREGROUND_SERVICE_IMMEDIATE);
        return builder.setContentTitle("球 · 本局连接保留中")
                .setContentText("短暂切后台，最多保留 2 分钟；点击返回游戏")
                .setSmallIcon(android.R.drawable.stat_notify_sync_noanim)
                .setContentIntent(content).setCategory(Notification.CATEGORY_SERVICE)
                .setPriority(Notification.PRIORITY_LOW).setOnlyAlertOnce(true)
                .setOngoing(true).setShowWhen(false).setLocalOnly(true).build();
    }

    private void finishLease() {
        synchronized (GATE) {
            if (leaseGeneration == generation) { generation++; requestedDeadline = 0; }
        }
        releaseResources();
        stopSelf();
    }

    private void releaseResources() {
        handler.removeCallbacks(expire);
        if (wakeLock != null) {
            try { if (wakeLock.isHeld()) wakeLock.release(); }
            catch (RuntimeException ignored) { }
            wakeLock = null;
        }
        stopForeground(STOP_FOREGROUND_REMOVE);
    }

    @Override public void onTimeout(int startId) { finishLease(); }
    @Override public void onTimeout(int startId, int fgsType) { finishLease(); }
    @Override public void onTaskRemoved(Intent rootIntent) { finishLease(); }
    @Override public void onDestroy() { finishLease(); super.onDestroy(); }
    @Override public IBinder onBind(Intent intent) { return null; }
}
