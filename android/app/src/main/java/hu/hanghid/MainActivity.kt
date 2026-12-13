package hu.hanghid

import android.Manifest
import android.app.Activity
import android.content.Intent
import android.content.pm.PackageManager
import android.content.res.ColorStateList
import android.os.Build
import android.os.Bundle
import android.os.Handler
import android.os.Looper
import android.view.View
import android.widget.Button
import android.widget.EditText
import android.widget.ProgressBar
import android.widget.SeekBar
import android.widget.Switch
import android.widget.TextView
import android.widget.Toast
import kotlin.concurrent.thread
import kotlin.math.log10
import kotlin.math.max

class MainActivity : Activity() {

    private companion object {
        const val REQ_PERMISSIONS = 1
    }

    private lateinit var ipField: EditText
    private lateinit var searchButton: Button
    private lateinit var startButton: Button
    private lateinit var statusText: TextView
    private lateinit var statusDot: View
    private lateinit var playSwitch: Switch
    private lateinit var micSwitch: Switch
    private lateinit var nsSwitch: Switch
    private lateinit var muteButton: Button
    private lateinit var pcMeter: ProgressBar
    private lateinit var micMeter: ProgressBar
    private lateinit var gainSeek: SeekBar
    private lateinit var gainValue: TextView
    private lateinit var bufferSeek: SeekBar
    private lateinit var bufferValue: TextView

    private val handler = Handler(Looper.getMainLooper())
    private val prefs by lazy { getSharedPreferences("hanghid", MODE_PRIVATE) }
    private var shownServiceStatus: String? = null
    private var searching = false
    private var pcDisplay = 0f
    private var micDisplay = 0f
    private var tick = 0

    private val refresher = object : Runnable {
        override fun run() {
            updateMeters()
            if (tick++ % 10 == 0) refreshUi()
            handler.postDelayed(this, 40)
        }
    }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        setContentView(R.layout.activity_main)

        ipField = findViewById(R.id.ipField)
        searchButton = findViewById(R.id.searchButton)
        startButton = findViewById(R.id.startButton)
        statusText = findViewById(R.id.statusText)
        statusDot = findViewById(R.id.statusDot)
        playSwitch = findViewById(R.id.playSwitch)
        micSwitch = findViewById(R.id.micSwitch)
        nsSwitch = findViewById(R.id.nsSwitch)
        muteButton = findViewById(R.id.muteButton)
        pcMeter = findViewById(R.id.pcMeter)
        micMeter = findViewById(R.id.micMeter)
        gainSeek = findViewById(R.id.gainSeek)
        gainValue = findViewById(R.id.gainValue)
        bufferSeek = findViewById(R.id.bufferSeek)
        bufferValue = findViewById(R.id.bufferValue)

        // Mentett értékek
        ipField.setText(prefs.getString("host", ""))
        playSwitch.isChecked = prefs.getBoolean("play", true)
        micSwitch.isChecked = prefs.getBoolean("mic", true)
        nsSwitch.isChecked = prefs.getBoolean("ns", false)
        LiveSettings.playGain = prefs.getFloat("gain", 1f)
        LiveSettings.playBufferMs = prefs.getInt("bufferMs", 80)
        LiveSettings.micMuted = prefs.getBoolean("muted", false)

        // Boost: 100..300% (5%-os lépésekben), puffer: 40..300 ms (10 ms-os lépésekben)
        gainSeek.progress = ((LiveSettings.playGain * 100 - 100) / 5).toInt().coerceIn(0, gainSeek.max)
        bufferSeek.progress = ((LiveSettings.playBufferMs - 40) / 10).coerceIn(0, bufferSeek.max)
        gainValue.text = "${(LiveSettings.playGain * 100).toInt()}%"
        bufferValue.text = "${LiveSettings.playBufferMs} ms"

        gainSeek.setOnSeekBarChangeListener(seekListener { progress ->
            val percent = 100 + progress * 5
            LiveSettings.playGain = percent / 100f
            gainValue.text = "$percent%"
            prefs.edit().putFloat("gain", LiveSettings.playGain).apply()
        })
        bufferSeek.setOnSeekBarChangeListener(seekListener { progress ->
            val ms = 40 + progress * 10
            LiveSettings.playBufferMs = ms
            bufferValue.text = "$ms ms"
            prefs.edit().putInt("bufferMs", ms).apply()
        })

        muteButton.setOnClickListener {
            LiveSettings.micMuted = !LiveSettings.micMuted
            prefs.edit().putBoolean("muted", LiveSettings.micMuted).apply()
            updateMuteUi()
        }
        searchButton.setOnClickListener { discover() }
        startButton.setOnClickListener {
            if (BridgeService.isRunning) stopBridge() else tryStart()
        }

        updateMuteUi()
    }

    override fun onResume() {
        super.onResume()
        shownServiceStatus = null
        handler.post(refresher)
    }

    override fun onPause() {
        handler.removeCallbacks(refresher)
        super.onPause()
    }

    private fun seekListener(onChange: (Int) -> Unit) = object : SeekBar.OnSeekBarChangeListener {
        override fun onProgressChanged(seekBar: SeekBar?, progress: Int, fromUser: Boolean) {
            if (fromUser) onChange(progress)
        }

        override fun onStartTrackingTouch(seekBar: SeekBar?) {}
        override fun onStopTrackingTouch(seekBar: SeekBar?) {}
    }

    private fun refreshUi() {
        val running = BridgeService.isRunning
        startButton.setText(if (running) R.string.stop else R.string.start)
        startButton.setBackgroundResource(if (running) R.drawable.btn_danger else R.drawable.btn_primary)
        for (v in listOf(ipField, playSwitch, micSwitch, nsSwitch)) v.isEnabled = !running
        searchButton.isEnabled = !running && !searching

        val status = BridgeService.status
        if (status != shownServiceStatus) {
            statusText.text = status
            shownServiceStatus = status
        }

        val dotColor = when {
            running && BridgeState.connected -> R.color.ok
            running -> R.color.accent
            else -> R.color.sub
        }
        statusDot.backgroundTintList = ColorStateList.valueOf(getColor(dotColor))
    }

    private fun toMeter(peak: Float): Float {
        if (peak <= 0.0001f) return 0f
        val db = 20f * log10(peak)
        return ((db + 60f) / 60f).coerceIn(0f, 1f)
    }

    private fun updateMeters() {
        pcDisplay = max(toMeter(BridgeState.takePcPeak()), pcDisplay - 0.03f)
        micDisplay = max(toMeter(BridgeState.takeMicPeak()), micDisplay - 0.03f)
        pcMeter.progress = (pcDisplay * 1000).toInt()
        micMeter.progress = (micDisplay * 1000).toInt()
    }

    private fun updateMuteUi() {
        val muted = LiveSettings.micMuted
        muteButton.text = if (muted) "Mikrofon némítva – koppints a bekapcsoláshoz" else "Mikrofon némítása"
        muteButton.setBackgroundResource(if (muted) R.drawable.btn_danger else R.drawable.btn_secondary)
        micMeter.alpha = if (muted) 0.3f else 1f
    }

    private fun tryStart() {
        val host = ipField.text.toString().trim()
        if (host.isEmpty()) {
            toast("Add meg a PC IP címét, vagy nyomj a Keresés gombra.")
            return
        }
        if (!playSwitch.isChecked && !micSwitch.isChecked) {
            toast("Kapcsolj be legalább egy irányt.")
            return
        }
        savePrefs()

        val needed = mutableListOf<String>()
        if (micSwitch.isChecked && !has(Manifest.permission.RECORD_AUDIO)) {
            needed += Manifest.permission.RECORD_AUDIO
        }
        if (Build.VERSION.SDK_INT >= 33 && !has(Manifest.permission.POST_NOTIFICATIONS)) {
            needed += Manifest.permission.POST_NOTIFICATIONS
        }

        if (needed.isEmpty()) startBridge() else requestPermissions(needed.toTypedArray(), REQ_PERMISSIONS)
    }

    override fun onRequestPermissionsResult(requestCode: Int, permissions: Array<out String>, grantResults: IntArray) {
        super.onRequestPermissionsResult(requestCode, permissions, grantResults)
        if (requestCode != REQ_PERMISSIONS) return

        val micOk = has(Manifest.permission.RECORD_AUDIO)
        if (micSwitch.isChecked && !micOk) {
            toast("Mikrofon engedély nélkül csak a PC hang megy át.")
        }
        if (playSwitch.isChecked || (micSwitch.isChecked && micOk)) startBridge()
    }

    private fun startBridge() {
        val intent = Intent(this, BridgeService::class.java)
            .setAction(BridgeService.ACTION_START)
            .putExtra(BridgeService.EXTRA_HOST, ipField.text.toString().trim())
            .putExtra(BridgeService.EXTRA_PLAY, playSwitch.isChecked)
            .putExtra(BridgeService.EXTRA_MIC, micSwitch.isChecked)
            .putExtra(BridgeService.EXTRA_NS, nsSwitch.isChecked)
        startForegroundService(intent)
    }

    private fun stopBridge() {
        startService(Intent(this, BridgeService::class.java).setAction(BridgeService.ACTION_STOP))
    }

    private fun discover() {
        searching = true
        searchButton.isEnabled = false
        statusText.text = "PC keresése a hálózaton…"

        thread(name = "hanghid-discovery") {
            val found = try { Discovery.find() } catch (_: Exception) { null }
            runOnUiThread {
                searching = false
                searchButton.isEnabled = !BridgeService.isRunning
                if (found != null) {
                    ipField.setText(found.first)
                    statusText.text = "Megtalálva: ${found.second} (${found.first})"
                    savePrefs()
                } else {
                    statusText.text = "Nem találtam a PC-t.\nFut a HangHíd a gépen? Ugyanazon a Wi-Fin vagytok?\nÍrd be kézzel az IP címet (a PC program kiírja)."
                }
            }
        }
    }

    private fun savePrefs() {
        prefs.edit()
            .putString("host", ipField.text.toString().trim())
            .putBoolean("play", playSwitch.isChecked)
            .putBoolean("mic", micSwitch.isChecked)
            .putBoolean("ns", nsSwitch.isChecked)
            .apply()
    }

    private fun has(permission: String) =
        checkSelfPermission(permission) == PackageManager.PERMISSION_GRANTED

    private fun toast(text: String) = Toast.makeText(this, text, Toast.LENGTH_LONG).show()
}
