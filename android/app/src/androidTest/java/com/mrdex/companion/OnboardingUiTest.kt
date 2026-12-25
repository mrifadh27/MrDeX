package com.mrdex.companion

import android.content.Context
import androidx.compose.ui.test.assertIsDisplayed
import androidx.compose.ui.test.junit4.createComposeRule
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.performClick
import androidx.test.core.app.ApplicationProvider
import androidx.test.ext.junit.runners.AndroidJUnit4
import com.mrdex.companion.ui.AppRoot
import com.mrdex.companion.ui.MrDeXTheme
import org.junit.After
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Before
import org.junit.Rule
import org.junit.Test
import org.junit.runner.RunWith

/** Runs on a device or emulator. Uses the debug build's own preferences and restores them afterwards. */
@RunWith(AndroidJUnit4::class)
class OnboardingUiTest {
    @get:Rule
    val compose = createComposeRule()

    private lateinit var container: AppContainer

    @Before
    fun setUp() {
        container = AppContainer(ApplicationProvider.getApplicationContext<Context>())
        container.prefs.update { it.copy(onboarded = false) }
    }

    @After
    fun tearDown() {
        container.prefs.update { it.copy(onboarded = false) }
    }

    @Test
    fun walksThroughThePagesAndShowsTheHomeScreenAfterwards() {
        compose.setContent { MrDeXTheme { AppRoot(container) } }

        compose.onNodeWithText("Welcome to MrDeX").assertIsDisplayed()
        compose.onNodeWithText("Use your phone from your computer").assertIsDisplayed()
        compose.onNodeWithText("Next").performClick()

        compose.onNodeWithText("What MrDeX asks for, and when").assertIsDisplayed()
        compose.onNodeWithText("Back").assertIsDisplayed()
        compose.onNodeWithText("Next").performClick()

        compose.onNodeWithText("Check this phone").assertIsDisplayed()
        assertFalse(container.prefs.state.value.onboarded)
        compose.onNodeWithText("Get started").performClick()

        compose.waitForIdle()
        assertTrue(container.prefs.state.value.onboarded)
        compose.onNodeWithText("Companion service").assertIsDisplayed()
    }

    @Test
    fun companionServiceIsNotRunningUntilTheOwnerStartsIt() {
        container.prefs.update { it.copy(onboarded = true) }
        compose.setContent { MrDeXTheme { AppRoot(container) } }
        compose.onNodeWithText("Start").assertIsDisplayed()
        compose.onNodeWithText("No computer is connected.").assertIsDisplayed()
    }
}
