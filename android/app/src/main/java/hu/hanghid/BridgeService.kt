package hu.hanghid

import android.Manifest
import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.app.Service
import android.content.Intent
import android.content.pm.PackageManager
import android.content.pm.ServiceInfo
import android.graphics.drawable.Icon
import android.net.wifi.WifiManager
import android.os.Build
import android.os.IBinder
import android.os.PowerManager

/**
 * Előtérben futó szolgáltatás, hogy a hang lezárt képernyővel / háttérben is menjen.
 */
class BridgeService : Service() {

    companion object {
        const val ACTION_START = "hu.hanghid.START"
        const val ACTION_STOP = "hu.hanghid.STOP"
        const val EXTRA_HOST = "host"
        const val EXTRA_PLAY = "play"
        const val EXTRA_MIC = "mic"
        const val EXTRA_NS = "ns"

        private const val CHANNEL_ID = "hanghid"
        private const val NOTIFICATION_ID = 1

        @Volatile var isRunning = false
            private set

        @Volatile var status = "Leállítva"
            private set
    }

    private var bridge: Bridge? = null
    @Volatile private var generation = 0
    private var wifiLock: WifiManager.WifiLock? = null
    private var wakeLock: PowerManager.WakeLock? = null

    override fun onBind(intent: Intent?): IBinder? = null

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        if (intent?.action != ACTION_START) {
            stopSelf()
            return START_NOT_STICKY
        }

        val host = intent.getStringExtra(EXTRA_HOST).orEmpty()
        val play = intent.getBooleanExtra(EXTRA_PLAY, true)
        val mic = intent.getBooleanExtra(EXTRA_MIC, true) &&
            checkSelfPermission(Manifest.permission.RECORD_AUDIO) == PackageManager.PERMISSION_GRANTED
        val noiseSuppression = intent.getBooleanExtra(EXTRA_NS, false)

        createChannel()
        startForegroundCompat(buildNotification("Kapcsolódás…"), mic)
        acquireLocks()

        bridge?.stop()
        val gen = ++generation
        isRunning = true
        status = "Kapcsolódás…"
        bridge = Bridge(applicationContext, host, play, mic, noiseSuppression) { text ->
            if (gen == generation && isRunning) updateStatus(text)
        }.also { it.start() }

        return START_NOT_STICKY
    }

    override fun onDestroy() {
        isRunning = false
        generation++
        bridge?.stop()
        bridge = null
        releaseLocks()
        BridgeState.connected = false
        status = "Leállítva"
        super.onDestroy()
    }

    private fun updateStatus(text: String) {
        status = text
        getSystemService(NotificationManager::class.java)
            .notify(NOTIFICATION_ID, buildNotification(text.substringBefore('\n')))
    }

    private fun startForegroundCompat(notification: Notification, mic: Boolean) {
        if (Build.VERSION.SDK_INT >= 29) {
            var type = ServiceInfo.FOREGROUND_SERVICE_TYPE_MEDIA_PLAYBACK
            if (mic && Build.VERSION.SDK_INT >= 30) {
                type = type or ServiceInfo.FOREGROUND_SERVICE_TYPE_MICROPHONE
            }
            startForeground(NOTIFICATION_ID, notification, type)
        } else {
            startForeground(NOTIFICATION_ID, notification)
        }
    }

    private fun createChannel() {
        val channel = NotificationChannel(CHANNEL_ID, "HangHíd", NotificationManager.IMPORTANCE_LOW)
        getSystemService(NotificationManager::class.java).createNotificationChannel(channel)
    }

    private fun buildNotification(text: String): Notification {
        val open = PendingIntent.getActivity(
            this, 0,
            Intent(this, MainActivity::class.java).addFlags(Intent.FLAG_ACTIVITY_SINGLE_TOP),
            PendingIntent.FLAG_IMMUTABLE,
        )
        val stop = PendingIntent.getService(
            this, 1,
            Intent(this, BridgeService::class.java).setAction(ACTION_STOP),
            PendingIntent.FLAG_IMMUTABLE,
        )
        return Notification.Builder(this, CHANNEL_ID)
            .setSmallIcon(R.drawable.ic_stat)
            .setContentTitle("HangHíd fut")
            .setContentText(text)
            .setContentIntent(open)
            .setOngoing(true)
            .setOnlyAlertOnce(true)
            .addAction(
                Notification.Action.Builder(
                    Icon.createWithResource(this, android.R.drawable.ic_media_pause),
                    "Leállítás",
                    stop,
                ).build(),
            )
            .build()
    }

    @Suppress("DEPRECATION", "WakelockTimeout")
    private fun acquireLocks() {
        if (wifiLock == null) {
            val wifi = applicationContext.getSystemService(WifiManager::class.java)
            val mode = if (Build.VERSION.SDK_INT >= 29) {
                WifiManager.WIFI_MODE_FULL_LOW_LATENCY
            } else {
                WifiManager.WIFI_MODE_FULL_HIGH_PERF
            }
            wifiLock = wifi.createWifiLock(mode, "hanghid:wifi").apply {
                setReferenceCounted(false)
                acquire()
            }
        }
        if (wakeLock == null) {
            val power = getSystemService(PowerManager::class.java)
            wakeLock = power.newWakeLock(PowerManager.PARTIAL_WAKE_LOCK, "hanghid:audio").apply {
                setReferenceCounted(false)
                acquire()
            }
        }
    }

    private fun releaseLocks() {
        wifiLock?.let { if (it.isHeld) it.release() }
        wifiLock = null
        wakeLock?.let { if (it.isHeld) it.release() }
        wakeLock = null
    }
}
