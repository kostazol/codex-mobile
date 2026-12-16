import groovy.json.JsonSlurper
import groovy.json.JsonOutput
import org.gradle.api.artifacts.component.ModuleComponentIdentifier
import org.gradle.api.artifacts.repositories.MavenArtifactRepository
import org.gradle.api.artifacts.result.UnresolvedDependencyResult
import org.gradle.api.artifacts.dsl.RepositoryHandler
import org.jetbrains.kotlin.gradle.dsl.JvmTarget
import org.jetbrains.kotlin.gradle.tasks.KotlinJvmCompile
import java.io.File
import java.security.MessageDigest
import com.android.build.api.artifact.ScopedArtifact
import com.android.build.api.variant.ScopedArtifacts
import org.gradle.process.ExecOperations
import javax.inject.Inject

plugins {
    id("com.android.application")
    id("org.jetbrains.kotlin.android")
    id("org.jetbrains.kotlin.plugin.compose")
    id("org.jetbrains.kotlin.plugin.serialization")
}

abstract class InstrumentationKeepTask @Inject constructor(private val process: ExecOperations) : DefaultTask() {
    @get:Classpath abstract val targetJars: ListProperty<RegularFile>
    @get:Classpath abstract val targetDirectories: ListProperty<Directory>
    @get:Classpath abstract val sourceJars: ListProperty<RegularFile>
    @get:Classpath abstract val sourceDirectories: ListProperty<Directory>
    @get:Classpath abstract val libraries: ConfigurableFileCollection
    @get:InputFiles @get:PathSensitive(PathSensitivity.NONE) abstract val toolingInputs: ConfigurableFileCollection
    @get:InputFile @get:PathSensitive(PathSensitivity.NONE) abstract val script: RegularFileProperty
    @get:Input abstract val javaRuntime: Property<String>
    @get:OutputFile abstract val rules: RegularFileProperty
    @get:OutputFile abstract val receipt: RegularFileProperty
    @TaskAction fun infer() {
        val manifest = temporaryDir.resolve("scoped-inputs.json")
        manifest.writeText(JsonOutput.toJson(mapOf("schema" to 1, "variant" to "preview",
            "targetJars" to targetJars.get().map { it.asFile.absolutePath },
            "targetDirectories" to targetDirectories.get().map { it.asFile.absolutePath },
            "sourceJars" to sourceJars.get().map { it.asFile.absolutePath },
            "sourceDirectories" to sourceDirectories.get().map { it.asFile.absolutePath },
            "libraries" to libraries.files.map { it.absolutePath }.distinct().sorted())))
        process.exec { commandLine("node", script.get().asFile.absolutePath, "--inputs", manifest.absolutePath, "--output", rules.get().asFile.absolutePath) }.assertNormalExitValue()
    }
}

val performancePolicy = JsonSlurper().parse(rootProject.file("../../contracts/performance-policy.json")) as Map<*, *>
val stableKotlinModuleName = performancePolicy["kotlinModuleName"] as String
require(stableKotlinModuleName.matches(Regex("[A-Za-z][A-Za-z0-9_]*")))
val unoptimizedBenchmark = providers.gradleProperty("codexPerformanceUnoptimized").orElse("false").get().toBooleanStrict()
val mainKotlinTasks = setOf("compileDebugKotlin", "compileReleaseKotlin", "compilePreviewKotlin", "compileBenchmarkKotlin", "compileProfileKotlin")
tasks.withType<KotlinJvmCompile>().configureEach {
    // Compiler-generated serializer/internal names must match the collected
    // rules in every main variant. Test compilations retain their own identity.
    if (name in mainKotlinTasks) compilerOptions.moduleName.set(stableKotlinModuleName)
}

tasks.register("performanceConfiguration") {
    // Task argument order does not make this export wait for parallel builds.
    // Bind the receipt to finished outputs, including a fresh direct invocation.
    val selectedMode = providers.gradleProperty("codexPerformanceMode").orElse("measure").get()
    // Provider<String> carries no task dependency; use an actual task reference.
    dependsOn("assemblePreview", if (selectedMode == "profile") "assembleProfile" else "assembleBenchmark")
    val destination = layout.buildDirectory.file("reports/performance/configuration.json")
    outputs.file(destination)
    outputs.upToDateWhen { false }
    doLast {
        val runId = providers.gradleProperty("codexPerformanceRunId").orNull
        require(runId != null && runId.matches(Regex("[a-f0-9]{8}(-[a-f0-9]{4}){3}-[a-f0-9]{12}")))
        val mode = providers.gradleProperty("codexPerformanceMode").orNull
        require(mode in setOf("before", "measure", "profile"))
        val app = project.extensions.getByType(com.android.build.api.dsl.ApplicationExtension::class.java)
        val variants = listOf("release", "preview", "benchmark", "profile").associateWith { name ->
            val type = app.buildTypes.getByName(name)
            mapOf("minify" to type.isMinifyEnabled, "shrinkResources" to type.isShrinkResources,
                "debuggable" to type.isDebuggable, "proguardFiles" to type.proguardFiles.map { it.name }.sorted())
        }
        val modules = mainKotlinTasks.sorted().associateWith { name ->
            (tasks.getByName(name) as KotlinJvmCompile).compilerOptions.moduleName.get()
        }
        fun hash(file: java.io.File): String {
            require(file.isFile) { "Performance output is missing" }
            val digest = MessageDigest.getInstance("SHA-256")
            file.inputStream().use { input ->
                val buffer = ByteArray(65536)
                while (true) { val count = input.read(buffer); if (count < 0) break; digest.update(buffer, 0, count) }
            }
            return digest.digest().joinToString("") { "%02x".format(it) }
        }
        val target = if (mode == "profile") "profile" else "benchmark"
        val artifactOutputs = listOf("preview", target).associateWith { name ->
            val optimized = app.buildTypes.getByName(name).isMinifyEnabled
            mapOf("apkSha256" to hash(layout.buildDirectory.file("outputs/apk/$name/app-$name.apk").get().asFile),
                "mappingSha256" to if (optimized) hash(layout.buildDirectory.file("outputs/mapping/$name/mapping.txt").get().asFile) else null,
                "configurationSha256" to if (optimized) hash(layout.buildDirectory.file("outputs/mapping/$name/configuration.txt").get().asFile) else null)
        }
        val file = destination.get().asFile
        file.parentFile.mkdirs()
        file.writeText(JsonOutput.toJson(mapOf("schema" to 1, "runId" to runId, "mode" to mode,
            "variants" to variants, "mainKotlinModules" to modules, "unoptimizedBenchmark" to unoptimizedBenchmark, "artifactOutputs" to artifactOutputs,
            "optimizedResourceShrinking" to providers.gradleProperty("android.r8.optimizedResourceShrinking").orElse("false").get().toBooleanStrict(),
            "fullMode" to providers.gradleProperty("android.enableR8.fullMode").orElse("true").get().toBooleanStrict())), Charsets.UTF_8)
    }
}

tasks.register("securityCoordinates") {
    dependsOn(":performance:securityCoordinates")
    group = "verification"
    description = "Export freshly resolved app and performance tooling coordinates without private source data"
    val destination = layout.buildDirectory.file("reports/security/runtime-coordinates.json")
    outputs.file(destination)
    outputs.upToDateWhen { false }
    doLast {
        val runId = providers.gradleProperty("codexSecurityRunId").orNull
        require(runId != null && runId.matches(Regex("[a-f0-9]{8}(-[a-f0-9]{4}){3}-[a-f0-9]{12}"))) { "A fresh security run ID is required" }
        val repositories = rootProject.extensions.extraProperties.get("codexMobileRuntimeSecurityRepositories") as RepositoryHandler
        val publicSourcesOnly = repositories.isNotEmpty() && repositories.all { repository ->
            repository is MavenArtifactRepository && repository.url.userInfo == null &&
                repository.url.toString().trimEnd('/') in setOf("https://dl.google.com/dl/android/maven2", "https://repo.maven.apache.org/maven2")
        }
        require(publicSourcesOnly) { "Security export will not disclose coordinates from unreviewed repositories" }
        fun coordinates(configuration: org.gradle.api.artifacts.Configuration): List<Map<String, String>> {
            val result = configuration.incoming.resolutionResult
            require(result.allDependencies.none { it is UnresolvedDependencyResult }) { "Unresolved runtime dependencies cannot form a security inventory" }
            return result.allComponents.mapNotNull { component ->
                (component.id as? ModuleComponentIdentifier)?.let { id -> mapOf("ecosystem" to "Maven", "name" to "${id.group}:${id.module}", "version" to id.version) }
            }.distinct().sortedBy { "${it["name"]}:${it["version"]}" }.also { require(it.isNotEmpty()) }
        }
        val variants = listOf("previewRuntimeClasspath", "releaseRuntimeClasspath").associateWith { coordinates(configurations.getByName(it)) }
        val producer = JsonSlurper().parse(rootProject.file("performance/build/reports/security/runtime-coordinates.json")) as Map<*, *>
        require(producer["schema"] == 1 && producer["runId"] == runId && producer["publicSourcesOnly"] == true) { "Fresh public performance coordinates are required" }
        val producerVariants = producer["variants"] as Map<*, *>
        require(producerVariants.keys == setOf("benchmarkRuntimeClasspath", "profileRuntimeClasspath"))
        val tooling = mapOf(
            "appBenchmarkRuntimeClasspath" to coordinates(configurations.getByName("benchmarkRuntimeClasspath")),
            "appProfileRuntimeClasspath" to coordinates(configurations.getByName("profileRuntimeClasspath")),
            "performanceBenchmarkRuntimeClasspath" to requireNotNull(producerVariants["benchmarkRuntimeClasspath"]),
            "performanceProfileRuntimeClasspath" to requireNotNull(producerVariants["profileRuntimeClasspath"]),
        )
        val instrumentation = mapOf("appPreviewAndroidTestRuntimeClasspath" to coordinates(configurations.getByName("previewAndroidTestRuntimeClasspath")))
        val file = destination.get().asFile
        file.parentFile.mkdirs()
        file.writeText(JsonOutput.toJson(mapOf("schema" to 3, "runId" to runId, "publicSourcesOnly" to publicSourcesOnly, "variants" to variants, "tooling" to tooling, "instrumentation" to instrumentation)), Charsets.UTF_8)
    }
}
android {
    namespace = "dev.codex.mobile"
    compileSdk = 36
    buildToolsVersion = "36.0.0"
    defaultConfig {
        val channelOverride = providers.environmentVariable("CODEX_MOBILE_DELIVERY_CONFIG").orNull
        val channelFile = if (channelOverride == null) rootProject.file("../../config/delivery.json")
            else file(channelOverride).also { require(File(channelOverride).isAbsolute && it.isFile) }
        val channel = JsonSlurper().parse(channelFile) as Map<*, *>
        val repository = (channel["repository"] as? String).orEmpty()
        val privateChannel = requireNotNull(channel["private"] as? Boolean) { "Release channel visibility is required" }
        require(repository.isEmpty() || repository.matches(Regex("[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+")))
        buildConfigField("String", "APP_UPDATE_REPOSITORY", "\"$repository\"")
        buildConfigField("boolean", "APP_UPDATE_PRIVATE_CHANNEL", privateChannel.toString())
        val localPush = rootProject.file("../../.local/push-public.json")
        val pushFile = if (localPush.isFile) localPush else rootProject.file("../../config/push-public.json")
        val push = JsonSlurper().parse(pushFile) as Map<*, *>
        manifestPlaceholders["codexMobilePushConfiguration"] =
            if (push.values.any { it is String && it.isNotBlank() }) "configured" else "neutral"
        mapOf("FIREBASE_PROJECT_ID" to "firebaseProjectId", "FIREBASE_APPLICATION_ID" to "firebaseApplicationId", "FIREBASE_SENDER_ID" to "firebaseSenderId", "FIREBASE_API_KEY" to "firebaseApiKey").forEach { (name, key) ->
            val value = (push[key] as? String).orEmpty()
            require(value.matches(Regex("[A-Za-z0-9_:.\\-]*")))
            buildConfigField("String", name, "\"$value\"")
        }
        applicationId = "dev.codex.mobile"
        minSdk = 28
        targetSdk = 36
        versionCode = 114
        versionName = "0.11.100"
        buildConfigField("boolean", "ALLOW_LOOPBACK_HTTP", "false")
        testInstrumentationRunner = "androidx.test.runner.AndroidJUnitRunner"
    }
    signingConfigs {
        getByName("debug") {
            storeFile = rootProject.file("../../.local/signing/debug.keystore")
            storePassword = "android"
            keyAlias = "androiddebugkey"
            keyPassword = "android"
        }
        create("releaseExternal") {
            System.getenv("CODEX_MOBILE_KEYSTORE")?.let { storeFile = file(it) }
            storePassword = System.getenv("CODEX_MOBILE_STORE_PASSWORD")
            keyAlias = System.getenv("CODEX_MOBILE_KEY_ALIAS")
            keyPassword = System.getenv("CODEX_MOBILE_KEY_PASSWORD")
        }
    }
    buildTypes {
        debug { applicationIdSuffix = ".debug"; buildConfigField("boolean", "ALLOW_LOOPBACK_HTTP", "true") }
        release {
            signingConfig = signingConfigs.getByName("releaseExternal")
            isMinifyEnabled = true
            isShrinkResources = true
            proguardFiles(getDefaultProguardFile("proguard-android-optimize.txt"))
        }
        create("preview") {
            initWith(getByName("release"))
            applicationIdSuffix = ".debug" // Installed identity predates the hardened variant.
            signingConfig = signingConfigs.getByName("debug")
            isDebuggable = false
            isJniDebuggable = false
            matchingFallbacks += listOf("release")
            // Preserve the already-supported literal local origins independently
            // of debugging. Every non-local origin still requires system-trusted TLS.
            buildConfigField("boolean", "ALLOW_LOOPBACK_HTTP", "true")
        }
        create("benchmark") {
            initWith(getByName("preview"))
            matchingFallbacks += listOf("preview", "release")
            // The explicit before experiment changes only its measurement target.
            // Shipping preview/release retain their optimized configuration.
            if (unoptimizedBenchmark) {
                isMinifyEnabled = false
                isShrinkResources = false
            }
        }
        create("profile") {
            initWith(getByName("benchmark"))
            // Collect readable app rules before R8 transforms their descriptors.
            // This is a producer only; distribution and measurement retain R8.
            isMinifyEnabled = false
            isShrinkResources = false
        }
    }
    testBuildType = "preview"
    compileOptions { sourceCompatibility = JavaVersion.VERSION_17; targetCompatibility = JavaVersion.VERSION_17 }
    buildFeatures { compose = true; buildConfig = true }
    testOptions { unitTests.isReturnDefaultValues = true; animationsDisabled = true }
    sourceSets.getByName("test").resources.srcDir("../../../contracts/fixtures")
    sourceSets.getByName("test").resources.srcDir("../../../artifacts/feature-fixtures/android")
    sourceSets.getByName("androidTest").assets.srcDir("../../../artifacts/feature-fixtures/android")
    listOf("debug", "preview").forEach { variant ->
        sourceSets.getByName(variant).manifest.srcFile("src/local/AndroidManifest.xml")
    }
    listOf("debug", "preview", "benchmark", "profile").forEach { variant ->
        sourceSets.getByName(variant).res.srcDir("src/local/res")
    }
    packaging { resources.excludes += "/META-INF/{AL2.0,LGPL2.1}" }
}
kotlin { compilerOptions { jvmTarget.set(JvmTarget.JVM_17) } }

dependencies {
    implementation("com.google.firebase:firebase-messaging:26.0.1")
    implementation("androidx.work:work-runtime-ktx:2.12.0")
    // AndroidX Test bitmap capture requires SuspendToFutureAdapter (1.2.0).
    // Align the shared runtime: AGP consistently resolves tests against the app.
    implementation("androidx.concurrent:concurrent-futures-ktx:1.2.0")
    val composeBom = platform("androidx.compose:compose-bom:2025.12.01")
    implementation(composeBom)
    androidTestImplementation(composeBom)
    implementation("androidx.activity:activity-compose:1.11.0")
    implementation("androidx.lifecycle:lifecycle-viewmodel-compose:2.9.4")
    implementation("androidx.lifecycle:lifecycle-runtime-compose:2.9.4")
    implementation("androidx.compose.ui:ui")
    implementation("androidx.compose.material3:material3")
    implementation("org.jetbrains.kotlinx:kotlinx-serialization-json:1.9.0")
    implementation("com.squareup.okhttp3:okhttp:4.12.0")
    testImplementation("junit:junit:4.13.2")
    testImplementation("org.jetbrains.kotlinx:kotlinx-coroutines-test:1.10.2")
    androidTestImplementation("androidx.test.ext:junit:1.3.0")
    androidTestImplementation("androidx.test:runner:1.7.0")
    // Compose's older transitive Espresso calls a removed Test core method.
    // Keep the test framework aligned with core/runner 1.7.0.
    androidTestImplementation("androidx.test.espresso:espresso-core:3.7.0")
    androidTestImplementation("androidx.test.uiautomator:uiautomator:2.3.0")
    androidTestImplementation("androidx.compose.ui:ui-test-junit4")
    debugImplementation("androidx.compose.ui:ui-test-manifest")
    debugImplementation("androidx.compose.ui:ui-tooling")
}

val instrumentationUsage = tasks.register<InstrumentationKeepTask>("inferInstrumentationUsage") {
    val scripts = rootProject.file("../../scripts")
    script.set(scripts.resolve("instrumentation-keeps.mjs"))
    toolingInputs.from(fileTree(scripts) { include("instrumentation-keeps.mjs", "native-artifact-tools.mjs", "verified-gradle-jar.mjs", "bootstrap.mjs", "toolchain.lock.json", "java/InferInstrumentationKeeps.java") },
        rootProject.file("../../contracts/performance-policy.json"), rootProject.file("gradle/verification-metadata.xml"))
    javaRuntime.set(System.getProperty("java.runtime.version"))
    rules.set(layout.buildDirectory.file("intermediates/instrumentation-usage/rules.pro"))
    receipt.set(layout.buildDirectory.file("intermediates/instrumentation-usage/rules.pro.json"))
    libraries.from(androidComponents.sdkComponents.bootClasspath)
    libraries.from(androidComponents.sdkComponents.sdkDirectory.map { sdk ->
        fileTree(sdk.dir("platforms/android-${android.compileSdk}/optional")) { include("*.jar") }
    })
}
androidComponents.onVariants { variant ->
    if (variant.name == "preview") {
        val tests = requireNotNull(variant.androidTest) { "Accepted instrumentation inputs must remain available" }
        variant.artifacts.forScope(ScopedArtifacts.Scope.ALL).use(instrumentationUsage).toGet(
            ScopedArtifact.CLASSES, InstrumentationKeepTask::targetJars, InstrumentationKeepTask::targetDirectories)
        tests.artifacts.forScope(ScopedArtifacts.Scope.ALL).use(instrumentationUsage).toGet(
            ScopedArtifact.CLASSES, InstrumentationKeepTask::sourceJars, InstrumentationKeepTask::sourceDirectories)
    }
    if (variant.name in setOf("release", "preview", "benchmark"))
        variant.proguardFiles.add(instrumentationUsage.flatMap { it.rules })
}
