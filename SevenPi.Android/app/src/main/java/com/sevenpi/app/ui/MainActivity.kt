package com.sevenpi.app.ui

import android.Manifest
import android.content.Intent
import android.net.Uri
import android.os.Build
import android.os.Bundle
import androidx.activity.ComponentActivity
import androidx.activity.compose.setContent
import androidx.activity.enableEdgeToEdge
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.layout.WindowInsets
import androidx.compose.foundation.layout.consumeWindowInsets
import androidx.compose.foundation.layout.padding
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.filled.Chat
import androidx.compose.material.icons.filled.Email
import androidx.compose.material.icons.filled.Work
import androidx.compose.material3.Badge
import androidx.compose.material3.BadgedBox
import androidx.compose.material3.Icon
import androidx.compose.material3.NavigationBar
import androidx.compose.material3.NavigationBarItem
import androidx.compose.material3.Scaffold
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import androidx.navigation.NavController
import androidx.navigation.NavGraph.Companion.findStartDestination
import androidx.navigation.NavType
import androidx.navigation.compose.NavHost
import androidx.navigation.compose.composable
import androidx.navigation.compose.currentBackStackEntryAsState
import androidx.navigation.compose.rememberNavController
import androidx.navigation.navArgument
import com.sevenpi.app.SevenPiApp
import com.sevenpi.app.data.ComposeMode
import com.sevenpi.app.data.MailRef
import com.sevenpi.app.ui.chat.ChatScreen
import com.sevenpi.app.ui.conversations.ConversationsScreen
import com.sevenpi.app.ui.login.LoginScreen
import com.sevenpi.app.ui.mail.ComposeScreen
import com.sevenpi.app.ui.mail.MailboxScreen
import com.sevenpi.app.ui.mail.MessageScreen
import com.sevenpi.app.ui.newchat.NewChatScreen
import com.sevenpi.app.ui.theme.SevenPiTheme
import com.sevenpi.app.ui.work.AssignScreen
import com.sevenpi.app.ui.work.CreateShipmentScreen
import com.sevenpi.app.ui.work.WorkScreen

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
        val session by app.sessions.session.collectAsStateWithLifecycle()
        val displayName = session?.user?.displayName.orEmpty()
        val conversations by app.chat.conversations.collectAsStateWithLifecycle()
        val folders by app.mail.folders.collectAsStateWithLifecycle()
        val chatUnread = conversations.sumOf { it.unreadCount }
        val inboxUnread = folders.firstOrNull { it.role == "inbox" }?.unread ?: 0
        val route = nav.currentBackStackEntryAsState().value?.destination?.route
        val emailAllowed = session?.canUseEmail == true
        val tabs = setOf("conversations", "work", "mail")

        LaunchedEffect(pendingConversation) {
            pendingConversation?.let {
                nav.navigate("chat/$it") { launchSingleTop = true }
                pendingConversation = null
            }
        }

        fun switchTab(tab: String) = nav.navigate(tab) {
            popUpTo(nav.graph.findStartDestination().id) { saveState = true }
            launchSingleTop = true
            restoreState = true
        }

        Scaffold(
            contentWindowInsets = WindowInsets(0),
            bottomBar = {
                if (route in tabs) NavigationBar {
                    NavigationBarItem(
                        selected = route == "conversations",
                        onClick = { switchTab("conversations") },
                        icon = { TabIcon(chatUnread) { Icon(Icons.AutoMirrored.Filled.Chat, null) } },
                        label = { Text("Chats") },
                    )
                    NavigationBarItem(
                        selected = route == "work",
                        onClick = { switchTab("work") },
                        icon = { Icon(Icons.Filled.Work, null) },
                        label = { Text("Work") },
                    )
                    // Email is for team positions ranked 1 and 2 for now.
                    if (emailAllowed) NavigationBarItem(
                        selected = route == "mail",
                        onClick = { switchTab("mail") },
                        icon = { TabIcon(inboxUnread) { Icon(Icons.Filled.Email, null) } },
                        label = { Text("Email") },
                    )
                }
            },
        ) { outer ->
            NavHost(
                navController = nav,
                startDestination = "conversations",
                modifier = Modifier.padding(outer).consumeWindowInsets(outer),
            ) {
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

                composable("work") {
                    WorkScreen(
                        work = app.work,
                        onOpenShipment = { nav.navigate("work/assign/$it") },
                        onCreateShipment = { nav.navigate("work/new") },
                    )
                }
                composable("work/assign/{id}", arguments = listOf(navArgument("id") { type = NavType.IntType })) { entry ->
                    AssignScreen(app.work, entry.arguments?.getInt("id") ?: 0, onBack = { nav.popBackStack() })
                }
                composable("work/new") {
                    CreateShipmentScreen(app.work, onBack = { nav.popBackStack() })
                }

                composable("mail") {
                    MailboxScreen(
                        mail = app.mail,
                        onOpen = { item ->
                            when (val ref = item.ref) {
                                is MailRef.Mailbox -> nav.navigate("mail/read?f=${Uri.encode(ref.folder)}&u=${ref.uid}")
                                is MailRef.Project -> nav.navigate(
                                    "mail/project?p=${Uri.encode(ref.projectId)}&s=${ref.state}&file=${Uri.encode(ref.file)}"
                                )
                            }
                        },
                        onCompose = { nav.navigate("mail/compose?mode=${ComposeMode.New.name}") },
                    )
                }
                composable(
                    "mail/read?f={f}&u={u}",
                    arguments = listOf(stringArg("f"), longArg("u")),
                ) { entry ->
                    val args = entry.arguments
                    MessageScreen(
                        mail = app.mail,
                        ref = MailRef.Mailbox(args?.getString("f").orEmpty(), args?.getLong("u") ?: 0L),
                        displayName = displayName,
                        onBack = { nav.popBackStack() },
                        onCompose = { mode, source -> openCompose(nav, mode, source) },
                    )
                }
                composable(
                    "mail/project?p={p}&s={s}&file={file}",
                    arguments = listOf(stringArg("p"), stringArg("s"), stringArg("file")),
                ) { entry ->
                    val args = entry.arguments
                    MessageScreen(
                        mail = app.mail,
                        ref = MailRef.Project(
                            args?.getString("p").orEmpty(),
                            args?.getString("s")?.ifBlank { null } ?: "open",
                            args?.getString("file").orEmpty(),
                        ),
                        displayName = displayName,
                        onBack = { nav.popBackStack() },
                        onCompose = { mode, source -> openCompose(nav, mode, source) },
                    )
                }
                composable(
                    "mail/compose?mode={mode}&f={f}&u={u}",
                    arguments = listOf(stringArg("mode"), stringArg("f"), longArg("u")),
                ) { entry ->
                    val args = entry.arguments
                    val mode = runCatching { ComposeMode.valueOf(args?.getString("mode").orEmpty()) }.getOrDefault(ComposeMode.New)
                    val folder = args?.getString("f").orEmpty()
                    val uid = args?.getLong("u") ?: 0L
                    ComposeScreen(
                        mail = app.mail,
                        mode = mode,
                        source = if (folder.isNotEmpty() && uid > 0) MailRef.Mailbox(folder, uid) else null,
                        displayName = displayName,
                        onClose = { nav.popBackStack() },
                    )
                }
            }
        }
    }

    /** A resumed draft replaces the message screen, so Back returns to the list. */
    private fun openCompose(nav: NavController, mode: ComposeMode, source: MailRef.Mailbox) {
        nav.navigate("mail/compose?mode=${mode.name}&f=${Uri.encode(source.folder)}&u=${source.uid}") {
            if (mode == ComposeMode.Draft) popUpTo("mail")
        }
    }

    private fun stringArg(name: String) = navArgument(name) { type = NavType.StringType; defaultValue = "" }

    private fun longArg(name: String) = navArgument(name) { type = NavType.LongType; defaultValue = 0L }

    @Composable
    private fun TabIcon(count: Int, icon: @Composable () -> Unit) {
        if (count > 0) BadgedBox(badge = { Badge { Text(if (count > 99) "99+" else count.toString()) } }) { icon() }
        else icon()
    }

    companion object {
        const val EXTRA_CONVERSATION_ID = "conversationId"
    }
}
