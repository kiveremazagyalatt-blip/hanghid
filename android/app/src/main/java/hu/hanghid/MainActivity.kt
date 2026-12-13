package hu.hanghid

import android.Manifest
import android.app.Activity
import android.content.Intent
import android.content.pm.PackageManager
import android.os.Build
import android.os.Bundle
import android.os.Handler
import android.os.Looper
import android.widget.Button
import android.widget.CheckBox
import android.widget.EditText
import android.widget.TextView
import android.widget.Toast
import kotlin.concurrent.thread

class MainActivity : Activity() {

    private companion object {
        const val REQ_PERMISSIONS = 1
    }

    private lateinit var ipField: EditText
    private lateinit var searchButton: Button
    private lateinit var playBox: CheckBox
    private lateinit var micBox: CheckBox
    private lateinit var nsBox: CheckBox
    private lateinit var startButton: Button
    private lateinit var statusText: TextView

    private val handler = Handler(Looper.getMainLooper())
    private val prefs by lazy { getSharedPreferences("hanghid", MODE_PRIVATE) }
    private var shownServiceStatus: String? = null
    private var searching = false

    private val refresher = object : Runnable {
        override fun run() {
            refreshUi()
            handler.postDelayed(this, 500)
        }
    }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        setContentView(R.layout.activity_main)

        ipField = findViewById(R.id.ipField)
        searchButton = findViewById(R.id.searchButton)
        playBox = findViewById(R.id.playBox)
        micBox = findViewById(R.id.micBox)
        nsBox = findViewById(R.id.nsBox)
        startButton = findViewById(R.id.startButton)
        statusText = findViewById(R.id.statusText)

        ipField.setText(prefs.getString("host", ""))
        playBox.isChecked = prefs.getBoolean("play", true)
        micBox.isChecked = prefs.getBoolean("mic", true)
        nsBox.isChecked = prefs.getBoolean("ns", false)

        searchButton.setOnClickListener { discover() }
        startButton.setOnClickListener {
            if (BridgeService.isRunning) stopBridge() else tryStart()
        }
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

    private fun refreshUi() {
        val running = BridgeService.isRunning
        startButton.setText(if (running) R.string.stop else R.string.start)
        for (v in listOf(ipField, playBox, micBox, nsBox)) v.isEnabled = !running
        searchButton.isEnabled = !running && !searching

        val status = BridgeService.status
        if (status != shownServiceStatus) {
            statusText.text = status
            shownServiceStatus = status
        }
    }

    private fun tryStart() {
        val host = ipField.text.toString().trim()
        if (host.isEmpty()) {
            toast("Add meg a PC IP címét, vagy nyomj a Keresés gombra.")
            return
        }
        if (!playBox.isChecked && !micBox.isChecked) {
            toast("Kapcsolj be legalább egy irányt.")
            return
        }
        savePrefs()

        val needed = mutableListOf<String>()
        if (micBox.isChecked && !has(Manifest.permission.RECORD_AUDIO)) {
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
        if (micBox.isChecked && !micOk) {
            toast("Mikrofon engedély nélkül csak a PC hang megy át.")
        }
        if (playBox.isChecked || (micBox.isChecked && micOk)) startBridge()
    }

    private fun startBridge() {
        val intent = Intent(this, BridgeService::class.java)
            .setAction(BridgeService.ACTION_START)
            .putExtra(BridgeService.EXTRA_HOST, ipField.text.toString().trim())
            .putExtra(BridgeService.EXTRA_PLAY, playBox.isChecked)
            .putExtra(BridgeService.EXTRA_MIC, micBox.isChecked)
            .putExtra(BridgeService.EXTRA_NS, nsBox.isChecked)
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
            .putBoolean("play", playBox.isChecked)
            .putBoolean("mic", micBox.isChecked)
            .putBoolean("ns", nsBox.isChecked)
            .apply()
    }

    private fun has(permission: String) =
        checkSelfPermission(permission) == PackageManager.PERMISSION_GRANTED

    private fun toast(text: String) = Toast.makeText(this, text, Toast.LENGTH_LONG).show()
}
