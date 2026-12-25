package com.mrdex.companion

import android.os.Bundle
import androidx.activity.ComponentActivity
import androidx.activity.compose.setContent
import androidx.activity.enableEdgeToEdge
import com.mrdex.companion.ui.AppRoot
import com.mrdex.companion.ui.MrDeXTheme

class MainActivity : ComponentActivity() {
    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        enableEdgeToEdge()
        setContent {
            MrDeXTheme {
                AppRoot(appContainer)
            }
        }
    }
}
