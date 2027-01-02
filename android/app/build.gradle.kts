import com.android.build.gradle.internal.api.BaseVariantOutputImpl
import java.util.Properties

plugins {
    alias(libs.plugins.android.application)
    alias(libs.plugins.kotlin.android)
    alias(libs.plugins.kotlin.compose)
    alias(libs.plugins.kotlin.serialization)
}

val keystoreProps = Properties().apply {
    val f = rootProject.file("keystore.properties")
    if (f.exists()) f.inputStream().use { load(it) }
}

// One version for the whole project: the Windows project file is the only place where it is written.
val appVersion: String = Regex("<Version>(\\d+\\.\\d+\\.\\d+)</Version>")
    .find(rootProject.file("../src/app/ClaudeDns.csproj").readText())!!.groupValues[1]

android {
    namespace = "com.aidns.android"
    compileSdk = 35

    defaultConfig {
        applicationId = "com.aidns.android"
        minSdk = 26
        targetSdk = 35
        versionCode = appVersion.split('.').map(String::toInt).let { (a, b, c) -> a * 10000 + b * 100 + c }
        versionName = appVersion

        testInstrumentationRunner = "androidx.test.runner.AndroidJUnitRunner"
    }

    signingConfigs {
        val storePath = keystoreProps.getProperty("storeFile") ?: System.getenv("AIDNS_KEYSTORE_PATH")
        val storePass = keystoreProps.getProperty("storePassword") ?: System.getenv("AIDNS_KEYSTORE_PASSWORD")
        val alias = keystoreProps.getProperty("keyAlias") ?: System.getenv("AIDNS_KEY_ALIAS")
        val keyPass = keystoreProps.getProperty("keyPassword") ?: System.getenv("AIDNS_KEY_PASSWORD")
        if (!storePath.isNullOrBlank() && !storePass.isNullOrBlank() && !alias.isNullOrBlank() && !keyPass.isNullOrBlank()) {
            create("release") {
                storeFile = rootProject.file(storePath)
                storePassword = storePass
                keyAlias = alias
                keyPassword = keyPass
            }
        }
    }

    buildTypes {
        release {
            isMinifyEnabled = true
            isShrinkResources = true
            signingConfig = signingConfigs.findByName("release")
            proguardFiles(
                getDefaultProguardFile("proguard-android-optimize.txt"),
                "proguard-rules.pro"
            )
        }
        debug {
            applicationIdSuffix = ".debug"
        }
    }

    applicationVariants.all {
        val variantName = name
        val ver = defaultConfig.versionName
        outputs.all {
            (this as? BaseVariantOutputImpl)?.outputFileName =
                if (variantName == "release") "AiDns-v$ver.apk"
                else "AiDns-v$ver-$variantName.apk"
        }
    }

    compileOptions {
        sourceCompatibility = JavaVersion.VERSION_17
        targetCompatibility = JavaVersion.VERSION_17
    }

    kotlinOptions {
        jvmTarget = "17"
    }

    buildFeatures {
        compose = true
        buildConfig = true
    }

    testOptions {
        unitTests.isReturnDefaultValues = true
    }

    lint {
        checkReleaseBuilds = false
        abortOnError = false
    }
}

val syncProfilesCatalog by tasks.registering(Copy::class) {
    val sourceCatalog = rootProject.layout.projectDirectory.file("../src/app/profiles.json")
    from(sourceCatalog)
    into(layout.projectDirectory.dir("src/main/assets"))
}

tasks.named("preBuild") {
    dependsOn(syncProfilesCatalog)
}

dependencies {
    implementation(libs.androidx.core.ktx)
    implementation(libs.androidx.lifecycle.runtime.ktx)
    implementation(libs.androidx.lifecycle.runtime.compose)
    implementation(libs.androidx.lifecycle.viewmodel.compose)
    implementation(libs.androidx.activity.compose)
    implementation(platform(libs.androidx.compose.bom))
    implementation(libs.androidx.ui)
    implementation(libs.androidx.ui.graphics)
    implementation(libs.androidx.ui.tooling.preview)
    implementation(libs.androidx.material3)
    implementation(libs.androidx.material.icons.extended)
    implementation(libs.androidx.navigation.compose)
    implementation(libs.androidx.datastore.preferences)
    implementation(libs.okhttp)
    implementation(libs.kotlinx.serialization.json)
    implementation(libs.kotlinx.coroutines.android)

    testImplementation(libs.junit)
    testImplementation(libs.kotlinx.coroutines.test)
    debugImplementation(libs.androidx.ui.tooling)
}
