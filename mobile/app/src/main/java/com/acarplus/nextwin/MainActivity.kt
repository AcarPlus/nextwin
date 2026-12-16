package com.acarplus.nextwin

import android.content.Intent
import android.os.Bundle
import androidx.activity.ComponentActivity
import androidx.activity.compose.setContent
import androidx.activity.enableEdgeToEdge
import androidx.compose.runtime.mutableStateOf
import com.acarplus.nextwin.ui.NextwinApp
import com.acarplus.nextwin.ui.NextwinTheme

class MainActivity : ComponentActivity() {
    private val session get() = (application as App).session
    private val scanning = mutableStateOf(false)

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        enableEdgeToEdge()
        scanning.value = savedInstanceState?.getBoolean(SCANNING) == true
        // A recreated activity, or one opened from the recent apps, still carries the old link: it is not a new scan.
        if (savedInstanceState == null && intent.flags and Intent.FLAG_ACTIVITY_LAUNCHED_FROM_HISTORY == 0) open(intent)
        setContent { NextwinTheme { NextwinApp(session, scanning) } }
    }

    override fun onNewIntent(intent: Intent) {
        super.onNewIntent(intent)
        open(intent)
    }

    /** nextwin://pair from the phone's own camera app: the same as a scan, sending still needs "Back up". */
    private fun open(intent: Intent) {
        val link = intent.takeIf { it.action == Intent.ACTION_VIEW }?.dataString ?: return
        // The link holds the session key; it must not stay in the intent.
        setIntent(Intent(this, MainActivity::class.java))
        scanning.value = false
        session.begin(link)
    }

    override fun onSaveInstanceState(outState: Bundle) {
        super.onSaveInstanceState(outState)
        outState.putBoolean(SCANNING, scanning.value)
    }

    override fun onStart() {
        super.onStart()
        visible = true
    }

    override fun onStop() {
        visible = false
        super.onStop()
    }

    companion object {
        private const val SCANNING = "scanning"

        /** Read by the service: no "finished" notification while the user is looking at the result. */
        @Volatile
        var visible = false
            private set
    }
}
