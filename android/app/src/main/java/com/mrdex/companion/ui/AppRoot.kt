package com.mrdex.companion.ui

import androidx.activity.compose.BackHandler
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.padding
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.Home
import androidx.compose.material.icons.filled.Menu
import androidx.compose.material.icons.filled.Person
import androidx.compose.material.icons.filled.Phone
import androidx.compose.material.icons.filled.Settings
import androidx.compose.material3.Icon
import androidx.compose.material3.NavigationBar
import androidx.compose.material3.NavigationBarItem
import androidx.compose.material3.Scaffold
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.mrdex.companion.AppContainer
import com.mrdex.companion.ui.screens.AboutScreen
import com.mrdex.companion.ui.screens.ComputersScreen
import com.mrdex.companion.ui.screens.DashboardScreen
import com.mrdex.companion.ui.screens.DiagnosticsScreen
import com.mrdex.companion.ui.screens.FilesScreen
import com.mrdex.companion.ui.screens.MoreScreen
import com.mrdex.companion.ui.screens.OnboardingScreen
import com.mrdex.companion.ui.screens.PairScreen
import com.mrdex.companion.ui.screens.PrivacyScreen

enum class Tab(val label: String, val icon: ImageVector) {
    Home("Home", Icons.Filled.Home),
    Pairing("Pair", Icons.Filled.Phone),
    Computers("Computers", Icons.Filled.Person),
    Files("Files", Icons.Filled.Menu),
    More("More", Icons.Filled.Settings),
}

enum class MoreSub { Privacy, Diagnostics, About }

@Composable
fun AppRoot(container: AppContainer) {
    val prefs by container.prefs.state.collectAsStateWithLifecycle()
    if (!prefs.onboarded) {
        OnboardingScreen(container)
        return
    }

    var tab by rememberSaveable { mutableStateOf(Tab.Home) }
    var sub by rememberSaveable { mutableStateOf<MoreSub?>(null) }
    BackHandler(enabled = sub != null) { sub = null }

    Scaffold(
        bottomBar = {
            NavigationBar {
                Tab.entries.forEach { entry ->
                    NavigationBarItem(
                        selected = tab == entry,
                        onClick = {
                            tab = entry
                            if (entry != Tab.More) sub = null
                        },
                        icon = { Icon(entry.icon, contentDescription = null) },
                        label = { Text(entry.label) },
                    )
                }
            }
        },
    ) { padding ->
        Box(modifier = Modifier.padding(padding)) {
            when (tab) {
                Tab.Home -> DashboardScreen(container)
                Tab.Pairing -> PairScreen(container)
                Tab.Computers -> ComputersScreen(container)
                Tab.Files -> FilesScreen(container)
                Tab.More -> when (sub) {
                    null -> MoreScreen(onOpen = { sub = it })
                    MoreSub.Privacy -> PrivacyScreen(container)
                    MoreSub.Diagnostics -> DiagnosticsScreen(container)
                    MoreSub.About -> AboutScreen()
                }
            }
        }
    }
}
