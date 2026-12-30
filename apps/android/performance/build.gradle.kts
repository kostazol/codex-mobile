import groovy.json.JsonSlurper
import groovy.json.JsonOutput
import org.jetbrains.kotlin.gradle.dsl.JvmTarget
import org.gradle.api.artifacts.component.ModuleComponentIdentifier
import org.gradle.api.artifacts.result.UnresolvedDependencyResult
import org.gradle.api.artifacts.repositories.MavenArtifactRepository
import org.gradle.api.artifacts.dsl.RepositoryHandler

plugins {
    id("com.android.test")
}

val policy = JsonSlurper().parse(rootProject.file("../../contracts/performance-policy.json")) as Map<*, *>
val benchmarkVersion = policy["benchmarkVersion"] as String
require(benchmarkVersion.matches(Regex("[0-9]+\\.[0-9]+\\.[0-9]+")))
val wireRuntimeVersion = policy["wireRuntimeVersion"] as String
require(wireRuntimeVersion.matches(Regex("[0-9]+\\.[0-9]+\\.[0-9]+")))

tasks.register("securityCoordinates") {
    val destination = layout.buildDirectory.file("reports/security/runtime-coordinates.json")
    outputs.file(destination)
    outputs.upToDateWhen { false }
    doLast {
        val runId = providers.gradleProperty("codexSecurityRunId").orNull
        require(runId != null && runId.matches(Regex("[a-f0-9]{8}(-[a-f0-9]{4}){3}-[a-f0-9]{12}")))
        val repositories = rootProject.extensions.extraProperties.get("codexMobileRuntimeSecurityRepositories") as RepositoryHandler
        require(repositories.isNotEmpty() && repositories.all { repository ->
            repository is MavenArtifactRepository && repository.url.userInfo == null &&
                repository.url.toString().trimEnd('/') in setOf("https://dl.google.com/dl/android/maven2", "https://repo.maven.apache.org/maven2")
        })
        val variants = listOf("benchmarkRuntimeClasspath", "profileRuntimeClasspath").associateWith { name ->
            val result = configurations.getByName(name).incoming.resolutionResult
            require(result.allDependencies.none { it is UnresolvedDependencyResult })
            result.allComponents.mapNotNull { component -> (component.id as? ModuleComponentIdentifier)?.let { id -> mapOf("ecosystem" to "Maven", "name" to "${id.group}:${id.module}", "version" to id.version) } }
                .distinct().sortedBy { "${it["name"]}:${it["version"]}" }.also { require(it.isNotEmpty()) }
        }
        val file = destination.get().asFile
        file.parentFile.mkdirs()
        file.writeText(JsonOutput.toJson(mapOf("schema" to 1, "runId" to runId, "publicSourcesOnly" to true, "variants" to variants)), Charsets.UTF_8)
    }
}

android {
    namespace = "dev.codex.mobile.performance"
    compileSdk { version = release(37) { minorApiLevel = 1 } }
    buildToolsVersion = "36.0.0"
    targetProjectPath = ":app"
    defaultConfig {
        minSdk = 28
        targetSdk = 36
        testApplicationId = "dev.codex.mobile.performance"
        testInstrumentationRunner = "androidx.test.runner.AndroidJUnitRunner"
        require(policy["packageName"] == "dev.codex.mobile.debug")
        buildConfigField("String", "TARGET_PACKAGE", "\"dev.codex.mobile.debug\"")
        for ((field, key) in mapOf("STARTUP_ITERATIONS" to "startupIterations", "SCROLL_ITERATIONS" to "scrollIterations")) {
            val iterations = (policy[key] as Number).toInt()
            require(iterations >= 5)
            buildConfigField("int", field, iterations.toString())
        }
    }
    signingConfigs {
        getByName("debug") {
            storeFile = rootProject.file("../../.local/signing/debug.keystore")
            storePassword = "android"
            keyAlias = "androiddebugkey"
            keyPassword = "android"
        }
    }
    buildTypes {
        create("benchmark") { isDebuggable = true; signingConfig = signingConfigs.getByName("debug") }
        create("profile") { isDebuggable = true; signingConfig = signingConfigs.getByName("debug") }
    }
    buildFeatures { buildConfig = true }
    compileOptions { sourceCompatibility = JavaVersion.VERSION_17; targetCompatibility = JavaVersion.VERSION_17 }
    experimentalProperties["android.experimental.self-instrumenting"] = true
}

kotlin { compilerOptions { jvmTarget.set(JvmTarget.JVM_17) } }

dependencies {
    implementation("androidx.benchmark:benchmark-macro-junit4:$benchmarkVersion")
    constraints {
        for (module in listOf("wire-runtime", "wire-runtime-jvm")) {
            implementation("com.squareup.wire:$module") {
                version { strictly(wireRuntimeVersion) }
                because("Reviewed compatible patch for GHSA-9rm7-3qhh-h2mc in the trace-processor dependency; no security exception")
            }
        }
    }
    implementation("androidx.test.ext:junit:1.3.0")
    implementation("androidx.test:runner:1.7.0")
    implementation("androidx.test.uiautomator:uiautomator:2.4.1")
}
