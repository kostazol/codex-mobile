package dev.codex.mobile.performance

import androidx.benchmark.macro.junit4.BaselineProfileRule
import androidx.test.ext.junit.runners.AndroidJUnit4
import org.junit.Rule
import org.junit.Test
import org.junit.runner.RunWith

@RunWith(AndroidJUnit4::class)
class ConversationProfile {
    @get:Rule val profile = BaselineProfileRule()

    @Test fun startup() = profile.collect(
        packageName = BuildConfig.TARGET_PACKAGE,
        includeInStartupProfile = true,
        filterPredicate = { "Ldev/codex/mobile/" in it },
    ) { pressHome(); openPreparedConversation() }

    @Test fun reading() = profile.collect(
        packageName = BuildConfig.TARGET_PACKAGE,
        includeInStartupProfile = false,
        filterPredicate = { "Ldev/codex/mobile/" in it },
    ) {
        openPreparedConversation(restoreTail = true)
        readConversation()
    }
}
