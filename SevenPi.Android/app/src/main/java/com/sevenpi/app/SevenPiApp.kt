package com.sevenpi.app

import android.app.Application
import androidx.lifecycle.DefaultLifecycleObserver
import androidx.lifecycle.LifecycleOwner
import androidx.lifecycle.ProcessLifecycleOwner
import coil.ImageLoader
import coil.ImageLoaderFactory
import com.sevenpi.app.data.ChatApi
import com.sevenpi.app.data.ChatHubClient
import com.sevenpi.app.data.ChatRepository
import com.sevenpi.app.data.DashClient
import com.sevenpi.app.data.MailApi
import com.sevenpi.app.data.WorkApi
import com.sevenpi.app.data.WorkStore
import com.sevenpi.app.data.MailStore
import com.sevenpi.app.data.SecureStore
import com.sevenpi.app.data.SessionManager
import com.sevenpi.app.notify.Notifier
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.flow.distinctUntilChangedBy
import kotlinx.coroutines.launch
import okhttp3.OkHttpClient
import java.util.concurrent.TimeUnit

/** Builds the app's single set of services and connects chat while someone is signed in. */
class SevenPiApp : Application(), ImageLoaderFactory {
    lateinit var sessions: SessionManager
        private set
    lateinit var chat: ChatRepository
        private set
    lateinit var chatApi: ChatApi
        private set
    lateinit var mail: MailStore
        private set
    lateinit var work: WorkStore
        private set
    private lateinit var dash: DashClient
    private lateinit var http: OkHttpClient
    private lateinit var hub: ChatHubClient

    val appScope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate)

    override fun onCreate() {
        super.onCreate()
        val serverUrl = BuildConfig.SERVER_URL
        http = OkHttpClient.Builder()
            .connectTimeout(15, TimeUnit.SECONDS)
            .readTimeout(60, TimeUnit.SECONDS)
            .writeTimeout(120, TimeUnit.SECONDS)
            .build()
        sessions = SessionManager(http, SecureStore(this), serverUrl)
        chatApi = ChatApi(http, sessions, serverUrl)
        hub = ChatHubClient(sessions, serverUrl, appScope)
        chat = ChatRepository(chatApi, hub, sessions, appScope, Notifier(this))
        dash = DashClient(http, sessions, serverUrl)
        mail = MailStore(MailApi(dash), sessions, appScope)
        work = WorkStore(WorkApi(dash), appScope)

        // Connected while signed in; dropped and cleared at sign-out.
        appScope.launch {
            sessions.session.distinctUntilChangedBy { it?.user?.employeeId }.collect { session ->
                if (session != null) {
                    hub.start()
                    chat.refreshConversations()
                } else {
                    hub.stop()
                    chat.clear()
                    mail.clear()
                    work.clear()
                }
            }
        }

        ProcessLifecycleOwner.get().lifecycle.addObserver(object : DefaultLifecycleObserver {
            override fun onStart(owner: LifecycleOwner) {
                chat.setAppVisible(true)
                if (sessions.current != null) hub.start()
                // New mail since the app was last open (only if the Email tab was used).
                if (mail.access.value == com.sevenpi.app.data.MailAccess.Ready) mail.refreshAll()
            }

            override fun onStop(owner: LifecycleOwner) = chat.setAppVisible(false)
        })
    }

    /** Images in chats are loaded with the signed-in user's chat token. */
    override fun newImageLoader(): ImageLoader = ImageLoader.Builder(this)
        .okHttpClient {
            http.newBuilder().addInterceptor { chain ->
                val token = sessions.current?.chatToken
                val request = chain.request()
                if (token != null && request.url.toString().startsWith(BuildConfig.SERVER_URL)) {
                    chain.proceed(request.newBuilder().header("Authorization", "Bearer $token").build())
                } else chain.proceed(request)
            }.build()
        }
        .crossfade(true)
        .build()
}
