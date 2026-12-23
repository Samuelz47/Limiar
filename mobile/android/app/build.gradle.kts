import com.android.build.api.artifact.SingleArtifact

plugins {
    id("com.android.application")
    // O plugin Gradle do Flutter vem depois do plugin Android (ele aplica o do Kotlin).
    id("dev.flutter.flutter-gradle-plugin")
}

// AdMob (M4-T8, P-113; M4-T28, P-196): ID do APP no manifesto. Sem `-PadmobAppId=...` vale o ID de teste
// público do Google, só para dev/staging. No release, passar o ID real da conta AdMob do PO (nunca
// commitar):
//   flutter build appbundle --release ... -PadmobAppId=ca-app-pub-XXXXXXXXXXXXXXXX~YYYYYYYYYY
// (ou `admobAppId` em ~/.gradle/gradle.properties).
val admobTestAppIdPrefix = "ca-app-pub-3940256099942544~"
val admobAppId: String =
    (project.findProperty("admobAppId") as String?) ?: "${admobTestAppIdPrefix}3347511713"

// SEC-R121-02 (P-196): um build de RELEASE com o ID de app de teste **falha**: o release sairia sem
// receita (e, com `Ads__AdMob__AdUnitIds` vazio no servidor, creditando anúncio de teste em prod).
gradle.taskGraph.whenReady {
    val release = allTasks.any { t ->
        t.project == project &&
            (t.name.startsWith("assemble") || t.name.startsWith("bundle") || t.name.startsWith("package")) &&
            t.name.endsWith("Release")
    }
    if (release && admobAppId.startsWith(admobTestAppIdPrefix)) {
        throw GradleException(
            "Build de release com o ID de APP de teste do AdMob. " +
                "Passe -PadmobAppId=ca-app-pub-XXXXXXXXXXXXXXXX~YYYYYYYYYY (conta AdMob do PO).",
        )
    }
}

android {
    namespace = "tech.mastsoft.limiar"
    compileSdk = flutter.compileSdkVersion
    ndkVersion = flutter.ndkVersion

    compileOptions {
        sourceCompatibility = JavaVersion.VERSION_17
        targetCompatibility = JavaVersion.VERSION_17
    }

    defaultConfig {
        applicationId = "tech.mastsoft.limiar"
        minSdk = flutter.minSdkVersion
        targetSdk = flutter.targetSdkVersion
        versionCode = flutter.versionCode
        versionName = flutter.versionName
        // AdMob (M4-T8, P-113): ID do APP no manifesto (`admobAppId`, definido acima).
        manifestPlaceholders["admobAppId"] = admobAppId
    }

    buildTypes {
        release {
            // TODO(M4-T10/T11): assinatura de release com keystore própria (fora do git).
            signingConfig = signingConfigs.getByName("debug")
        }
    }
}

// SEC-M4L2-09 (b): o manifest que vai no APK é o MESCLADO com o dos plugins, e uma biblioteca pode mudar
// os atributos do <application>. Todo build de APK/AAB confere o resultado e falha se o backup voltar.
abstract class CheckBackupManifest : DefaultTask() {
    @get:InputFile
    abstract val mergedManifest: RegularFileProperty

    @TaskAction
    fun check() {
        val factory = javax.xml.parsers.DocumentBuilderFactory.newInstance()
        factory.isNamespaceAware = true
        val doc = factory.newDocumentBuilder().parse(mergedManifest.get().asFile)
        val app = doc.getElementsByTagName("application").item(0) as org.w3c.dom.Element
        val ns = "http://schemas.android.com/apk/res/android"
        val allowBackup = app.getAttributeNS(ns, "allowBackup")
        val rules = app.getAttributeNS(ns, "dataExtractionRules")
        if (allowBackup != "false" || rules != "@xml/data_extraction_rules") {
            throw GradleException(
                "Manifest mesclado com backup ligado (SEC-M4L2-09): " +
                    "allowBackup='$allowBackup', dataExtractionRules='$rules'.",
            )
        }
        logger.lifecycle("Backup desligado no manifest mesclado: allowBackup=$allowBackup, $rules")
    }
}

androidComponents {
    onVariants { variant ->
        val name = variant.name.replaceFirstChar { it.uppercase() }
        val check = tasks.register<CheckBackupManifest>("check${name}BackupManifest") {
            mergedManifest.set(variant.artifacts.get(SingleArtifact.MERGED_MANIFEST))
        }
        tasks.configureEach {
            if (this.name == "assemble$name" || this.name == "bundle$name") dependsOn(check)
        }
    }
}

kotlin {
    compilerOptions {
        jvmTarget = org.jetbrains.kotlin.gradle.dsl.JvmTarget.JVM_17
    }
}

flutter {
    source = "../.."
}
