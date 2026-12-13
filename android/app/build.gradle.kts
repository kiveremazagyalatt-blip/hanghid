plugins {
    id("com.android.application")
    id("org.jetbrains.kotlin.android")
}

android {
    namespace = "hu.hanghid"
    compileSdk = 35

    defaultConfig {
        applicationId = "hu.hanghid"
        minSdk = 26
        targetSdk = 35
        // GitHub Actions alatt minden build eggyel nagyobb verziószámot kap, így frissítésként települ.
        versionCode = System.getenv("GITHUB_RUN_NUMBER")?.toIntOrNull() ?: 1
        versionName = System.getenv("VERSION_NAME") ?: "2.0"
    }

    // Saját aláíró kulcs (opcionális): a GitHub Actions a secretekből adja át környezeti változóként.
    // Ha nincs megadva, a debug kulccsal írja alá – úgy is telepíthető.
    signingConfigs {
        System.getenv("HANGHID_KEYSTORE")?.let { path ->
            create("release") {
                storeFile = file(path)
                storePassword = System.getenv("HANGHID_KEYSTORE_PASSWORD")
                keyAlias = System.getenv("HANGHID_KEY_ALIAS")
                keyPassword = System.getenv("HANGHID_KEY_PASSWORD")
            }
        }
    }

    buildTypes {
        release {
            isMinifyEnabled = false
            signingConfig = signingConfigs.findByName("release") ?: signingConfigs.getByName("debug")
        }
    }

    compileOptions {
        sourceCompatibility = JavaVersion.VERSION_17
        targetCompatibility = JavaVersion.VERSION_17
    }
    kotlinOptions {
        jvmTarget = "17"
    }
}

// Nincs külső függőség – csak az Android SDK és a Kotlin standard library.
