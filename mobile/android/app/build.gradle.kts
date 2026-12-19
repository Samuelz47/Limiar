plugins {
    id("com.android.application")
    id("kotlin-android")
    // O plugin Gradle do Flutter vem depois dos plugins Android e Kotlin.
    id("dev.flutter.flutter-gradle-plugin")
}

android {
    namespace = "tech.mastsoft.limiar"
    compileSdk = flutter.compileSdkVersion
    ndkVersion = flutter.ndkVersion

    compileOptions {
        sourceCompatibility = JavaVersion.VERSION_17
        targetCompatibility = JavaVersion.VERSION_17
    }

    kotlinOptions {
        jvmTarget = JavaVersion.VERSION_17.toString()
    }

    defaultConfig {
        applicationId = "tech.mastsoft.limiar"
        minSdk = flutter.minSdkVersion
        targetSdk = flutter.targetSdkVersion
        versionCode = flutter.versionCode
        versionName = flutter.versionName
        // AdMob (M4-T8, P-113): ID do APP no manifesto. Sem `-PadmobAppId=...` vale o ID de teste
        // público do Google. No release, passar o ID real da conta AdMob do PO (nunca commitar):
        //   flutter build appbundle --release ... -PadmobAppId=ca-app-pub-XXXXXXXXXXXXXXXX~YYYYYYYYYY
        // (ou `admobAppId` em ~/.gradle/gradle.properties). `tools/check_ads_formats.sh --release`
        // recusa um binário de release com o ID de teste.
        manifestPlaceholders["admobAppId"] =
            (project.findProperty("admobAppId") as String?)
                ?: "ca-app-pub-3940256099942544~3347511713"
    }

    buildTypes {
        release {
            // TODO(M4-T10/T11): assinatura de release com keystore própria (fora do git).
            signingConfig = signingConfigs.getByName("debug")
        }
    }
}

flutter {
    source = "../.."
}
