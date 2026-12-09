package com.sevenpi.app.ui

import android.Manifest
import android.content.Intent
import android.os.Build
import android.os.Bundle
import androidx.activity.ComponentActivity
import androidx.activity.compose.setContent
import androidx.activity.enableEdgeToEdge
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import androidx.navigation.NavType
import androidx.navigation.compose.NavHost
import androidx.navigation.compose.composable
import androidx.navigation.compose.rememberNavController
import androidx.navigation.navArgument
import com.sevenpi.app.SevenPiApp
import com.sevenpi.app.ui.chat.ChatScreen
import com.sevenpi.app.ui.conversations.ConversationsScreen
import com.sevenpi.app.ui.login.LoginScreen
import com.sevenpi.app.ui.newchat.NewChatScreen
import com.sevenpi.app.ui.theme.SevenPiTheme

class MainActivity : ComponentActivity() {

    /** Conversation to open, from a tapped notification. */
    private var pendingConversation by mutableStateOf<String?>(null)

    private val notificationPermission = registerForActivityResult(ActivityResultContracts.RequestPermission()) { }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        enableEdgeToEdge()
        pendingConversation = intent.getStringExtra(EXTRA_CONVERSATION_ID)
        val app = application as SevenPiApp
        setContent {
            SevenPiTheme {
                val session by app.sessions.session.collectAsStateWithLifecycle()
                if (session == null) {
                    LoginScreen(app.sessions)
                } else {
                    LaunchedEffect(Unit) {
                        if (Build.VERSION.SDK_INT >= 33) notificationPermission.launch(Manifest.permission.POST_NOTIFICATIONS)
                    }
                    SignedIn(app)
                }
            }
        }
    }

    override fun onNewIntent(intent: Intent) {
        super.onNewIntent(intent)
        intent.getStringExtra(EXTRA_CONVERSATION_ID)?.let { pendingConversation = it }
    }

    @Composable
    private fun SignedIn(app: SevenPiApp) {
        val nav = rememberNavController()
        LaunchedEffect(pendingConversation) {
            pendingConversation?.let {
                nav.navigate("chat/$it") { launchSingleTop = true }
                pendingConversation = null
            }
        }
        NavHost(navController = nav, startDestination = "conversations") {
            composable("conversations") {
                ConversationsScreen(
                    app = app,
                    onOpen = { nav.navigate("chat/$it") },
                    onNewChat = { nav.navigate("new") },
                )
            }
            composable("new") {
                NewChatScreen(
                    chat = app.chat,
                    onBack = { nav.popBackStack() },
                    onStarted = { id -> nav.navigate("chat/$id") { popUpTo("conversations") } },
                )
            }
            composable("chat/{id}", arguments = listOf(navArgument("id") { type = NavType.StringType })) { entry ->
                ChatScreen(
                    app = app,
                    conversationId = entry.arguments?.getString("id").orEmpty(),
                    onBack = { nav.popBackStack() },
                )
            }
        }
    }

    companion object {
        const val EXTRA_CONVERSATION_ID = "conversationId"
    }
}
