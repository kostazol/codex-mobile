package dev.codex.mobile.performance

import androidx.benchmark.macro.BaselineProfileMode
import androidx.benchmark.macro.CompilationMode
import androidx.benchmark.macro.FrameTimingMetric
import androidx.benchmark.macro.MacrobenchmarkScope
import androidx.benchmark.macro.StartupMode
import androidx.benchmark.macro.StartupTimingMetric
import androidx.benchmark.macro.junit4.MacrobenchmarkRule
import androidx.test.ext.junit.runners.AndroidJUnit4
import org.junit.Rule
import org.junit.Test
import org.junit.runner.RunWith

@RunWith(AndroidJUnit4::class)
class ConversationBenchmark {
    @get:Rule val benchmark = MacrobenchmarkRule()

    @Test fun coldUncompiled() = cold(CompilationMode.None())
    @Test fun coldBaseline() = cold(CompilationMode.Partial(BaselineProfileMode.Require))
    @Test fun scrollUncompiled() = scroll(CompilationMode.None())
    @Test fun scrollBaseline() = scroll(CompilationMode.Partial(BaselineProfileMode.Require))

    private fun cold(compilation: CompilationMode) = benchmark.measureRepeated(
        packageName = BuildConfig.TARGET_PACKAGE,
        metrics = listOf(StartupTimingMetric()),
        iterations = BuildConfig.STARTUP_ITERATIONS,
        startupMode = StartupMode.COLD,
        compilationMode = compilation,
        setupBlock = { pressHome() },
        measureBlock = { openPreparedConversation() },
    )

    private fun scroll(compilation: CompilationMode) {
        lateinit var scope: MacrobenchmarkScope
        benchmark.measureRepeated(
            packageName = BuildConfig.TARGET_PACKAGE,
            metrics = listOf(FrameTimingMetric()),
            iterations = BuildConfig.SCROLL_ITERATIONS,
            compilationMode = compilation,
            setupBlock = { scope = this; openPreparedConversation(restoreTail = true) },
            measureBlock = { readConversation() },
        )
        scope.openPreparedConversation(restoreTail = true)
    }
}
