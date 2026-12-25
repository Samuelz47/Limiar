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

// Play Games (M4-T34, D-209): ids do console, só na configuração do build (nunca no repositório, que é
// público):
//   flutter build appbundle --release ... -PplayGamesAppId=<id do projeto do Play Games>
//     -PplayGamesServerClientId=<client id OAuth "Web" do servidor>.apps.googleusercontent.com
// No release, passar as duas na linha de comando: é lá que tools/check_release_defines.sh as confere
// (o que vier de gradle.properties ele não vê). Sem elas, debug e profile saem com a loja
// "indisponível" (o provider que inicializa o SDK fica desligado) e o RELEASE falha. O CI passa ids
// fictícios, que o guarda recusa.
val playGamesAppId: String = (project.findProperty("playGamesAppId") as String?) ?: ""
val playGamesServerClientId: String = (project.findProperty("playGamesServerClientId") as String?) ?: ""
val playGamesReady: Boolean =
    Regex("^[0-9]{8,20}$").matches(playGamesAppId) &&
        Regex("^[0-9]+-[A-Za-z0-9_]+\\.apps\\.googleusercontent\\.com$").matches(playGamesServerClientId)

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
    if (release && !playGamesReady) {
        throw GradleException(
            "Build de release sem os ids do Google Play Games (ausentes ou fora do formato). " +
                "Passe -PplayGamesAppId=<id do projeto> e " +
                "-PplayGamesServerClientId=<client id Web>.apps.googleusercontent.com (docs/05 §4.8.5).",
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
        manifestPlaceholders["playGamesEnabled"] = playGamesReady.toString()
        resValue("string", "play_games_app_id", if (playGamesReady) playGamesAppId else "")
        resValue("string", "play_games_server_client_id", if (playGamesReady) playGamesServerClientId else "")
    }

    buildFeatures {
        resValues = true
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
        logger.quiet("Backup desligado no manifest mesclado: allowBackup=$allowBackup, $rules")

        // SEC-R243-04: nenhuma activity do Play Games exportada, para uma versão nova do SDK não
        // trazer de volta a dos atalhos (ou outra) sem ninguém ver.
        val activities = doc.getElementsByTagName("activity")
        for (i in 0 until activities.length) {
            val activity = activities.item(i) as org.w3c.dom.Element
            val name = activity.getAttributeNS(ns, "name")
            if (name.startsWith("com.google.android.gms.games.") &&
                activity.getAttributeNS(ns, "exported") == "true"
            ) {
                throw GradleException("Activity do Play Games exportada no manifest mesclado (SEC-R243-04): $name")
            }
        }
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

dependencies {
    // Play Games Services v2 (M4-T34, D-209; Android SDK License): versão fixa. Ao subir, atualizar
    // tool/gen_native_licenses.py e rodar de novo.
    implementation("com.google.android.gms:play-services-games-v2:22.1.0")
    // Idade na abertura (M4-T43, D-213; Android SDK License, em beta): versão fixa, mesmo cuidado.
    implementation("com.google.android.play:age-signals:0.0.6")
    // Só nos testes de unidade (MOB-08); não vai no APK.
    testImplementation("junit:junit:4.13.2")
}
