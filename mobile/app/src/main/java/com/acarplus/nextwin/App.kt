package com.acarplus.nextwin

import android.app.Application
import com.acarplus.nextwin.data.Session

class App : Application() {
    val session: Session by lazy { Session(this) }
}
