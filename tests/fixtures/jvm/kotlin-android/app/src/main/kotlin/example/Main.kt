package example

import android.app.Activity
import android.os.Bundle
import androidx.tracing.Trace
import example.app.BuildConfig
import example.app.R
import example.library.libraryName

class Main : Activity() {
    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        Trace.beginSection(BuildConfig.FLAVOR)
        title = getString(R.string.title) + libraryName() + Price.name() + Kind.name() + Made.value
        Trace.endSection()
    }
}
