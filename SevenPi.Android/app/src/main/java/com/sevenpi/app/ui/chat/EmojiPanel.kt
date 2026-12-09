package com.sevenpi.app.ui.chat

import android.content.Context
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.lazy.grid.GridCells
import androidx.compose.foundation.lazy.grid.LazyVerticalGrid
import androidx.compose.foundation.lazy.grid.items
import androidx.compose.foundation.lazy.grid.rememberLazyGridState
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.PrimaryScrollableTabRow
import androidx.compose.material3.Tab
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp

private class EmojiCategory(val title: String, val icon: String, emoji: String) {
    val items: List<String> = emoji.trim().split(Regex("\\s+")).distinct()
}

// The same groups as the desktop picker. Plain Unicode, so the phone's own emoji font draws them.
private val Categories = listOf(
    EmojiCategory("Smileys", "😀", """
        😀 😃 😄 😁 😆 😅 🤣 😂 🙂 🙃 😉 😊 😇 🥰 😍 🤩 😘 😗 😚 😙 😋 😛 😜 🤪 😝 🤑 🤗 🤭 🤫 🤔
        🤐 🤨 😐 😑 😶 😏 😒 🙄 😬 😮‍💨 🤥 😌 😔 😪 🤤 😴 😷 🤒 🤕 🤢 🤮 🥵 🥶 🥴 😵 🤯 🤠 🥳 😎 🤓
        🧐 😕 😟 🙁 😮 😯 😲 😳 🥺 😦 😧 😨 😰 😥 😢 😭 😱 😖 😣 😞 😓 😩 😫 🥱 😤 😡 😠 🤬 😈 👿
        💀 💩 🤡 👻 👽 🤖 😺 😸 😹 😻 😼 😽 🙀 😿 😾
    """),
    EmojiCategory("People", "👍", """
        👋 🤚 🖐️ ✋ 🖖 👌 🤌 🤏 ✌️ 🤞 🤟 🤘 🤙 👈 👉 👆 👇 ☝️ 👍 👎 ✊ 👊 🤛 🤜 👏 🙌 👐 🤲 🤝 🙏
        ✍️ 💪 🦾 👀 👁️ 🧠 👶 🧒 👦 👧 🧑 👱 👨 🧔 👩 🧓 👴 👵 🙍 🙎 🙅 🙆 💁 🙋 🧏 🙇 🤦 🤷 👨‍💻 👩‍💻
        👨‍💼 👩‍💼 👨‍🔧 👩‍🔧 👷 💂 🕵️ 🧑‍🏫 🧑‍🎓 🏃 🚶 💃 🕺 👯 🧘
    """),
    EmojiCategory("Hearts", "❤️", """
        ❤️ 🧡 💛 💚 💙 💜 🖤 🤍 🤎 💔 ❣️ 💕 💞 💓 💗 💖 💘 💝 💟 ✅ ☑️ ✔️ ❌ ❎ ➕ ➖ ❓ ❗ ‼️ ⁉️
        💯 🔥 ⭐ 🌟 ✨ ⚡ 💥 💫 💤 💬 💭 🗯️ ♻️ ⚠️ 🚫 ⛔ 🔴 🟠 🟡 🟢 🔵 🟣 ⚫ ⚪ 🔺 🔻 🔶 🔷 🆗 🆕 🆒 🔝 ⏰ ⏳
    """),
    EmojiCategory("Nature", "🐻", """
        🐶 🐱 🐭 🐹 🐰 🦊 🐻 🐼 🐨 🐯 🦁 🐮 🐷 🐸 🐵 🙈 🙉 🙊 🐔 🐧 🐦 🐤 🦆 🦅 🦉 🐺 🐴 🦄 🐝 🦋
        🐌 🐞 🐢 🐍 🐙 🐬 🐳 🐟 🐘 🦒 🌸 🌹 🌺 🌻 🌼 🌷 🌱 🌲 🌳 🌴 🌵 🍀 🍁 🍂 ☀️ 🌤️ ⛅ 🌧️ ⛈️ 🌈 ❄️ 🌊
    """),
    EmojiCategory("Food", "🍔", """
        🍏 🍎 🍐 🍊 🍋 🍌 🍉 🍇 🍓 🍒 🍑 🥭 🍍 🥥 🥝 🍅 🥑 🥦 🌽 🥕 🥔 🍞 🧀 🥚 🍳 🥞 🍔 🍟 🍕 🌭
        🥪 🌮 🌯 🍝 🍜 🍛 🍚 🍙 🍱 🍣 🍤 🥟 🍦 🍩 🍪 🎂 🍰 🧁 🍫 🍬 🍭 ☕ 🍵 🧃 🥤 🧋 🍺 🍻 🥂 🍷
    """),
    EmojiCategory("Activity", "⚽", """
        ⚽ 🏀 🏈 ⚾ 🎾 🏐 🏉 🎱 🏓 🏸 🏏 🏑 🥊 🥋 ⛳ 🏹 🎣 🚴 🏋️ 🏊 🏆 🥇 🥈 🥉 🏅 🎖️ 🎉 🎊 🎈 🎁
        🎂 🎄 🎃 🎆 🎇 🧨 🎮 🕹️ 🎲 🧩 ♟️ 🎯 🎳 🎤 🎧 🎸 🎹 🥁 🎬 🎨
    """),
    EmojiCategory("Travel", "🚗", """
        🚗 🚕 🚙 🚌 🚎 🏎️ 🚓 🚑 🚒 🚚 🚛 🚜 🛵 🏍️ 🚲 🛴 🚨 🚆 🚇 🚊 ✈️ 🛫 🛬 🚀 🛸 🚁 ⛵ 🚤 🚢 ⚓
        🗺️ 🧭 🏠 🏡 🏢 🏬 🏭 🏗️ 🏥 🏦 🏨 🏫 ⛪ 🕌 🛕 🗼 🗽 🌉 🌃 🌅
    """),
    EmojiCategory("Objects", "💡", """
        💻 🖥️ 🖨️ ⌨️ 🖱️ 📱 ☎️ 📞 📠 🔋 🔌 💡 🔦 📷 📹 🎥 📺 📻 ⏱️ ⏰ 📅 📆 🗓️ 📇 📈 📉 📊 📋 📌 📍
        📎 🖇️ 📏 📐 ✂️ 🗂️ 📁 📂 🗃️ 🗄️ 🗑️ 🔒 🔓 🔑 🗝️ 🔨 🛠️ 🔧 🔩 ⚙️ 🧰 📦 📫 📬 📧 ✉️ 📨 📝 ✏️ 🖊️
        📖 📚 🔍 🔎 💰 💵 💳 🧾 💼 🎓
    """),
    EmojiCategory("Flags", "🏁", """
        🏁 🚩 🎌 🏴 🏳️ 🏳️‍🌈 🇮🇳 🇺🇸 🇬🇧 🇨🇦 🇦🇺 🇦🇪 🇸🇦 🇶🇦 🇸🇬 🇩🇪 🇫🇷 🇮🇹 🇪🇸 🇯🇵 🇨🇳 🇰🇷 🇧🇷 🇿🇦 🇳🇿
    """),
)

private const val MaxRecent = 27
private const val PrefsName = "emoji"
private const val RecentKey = "recent"

private fun loadRecent(context: Context): List<String> =
    context.getSharedPreferences(PrefsName, Context.MODE_PRIVATE).getString(RecentKey, null)
        ?.split('\n')?.filter { it.isNotBlank() }.orEmpty()

private fun saveRecent(context: Context, recent: List<String>) =
    context.getSharedPreferences(PrefsName, Context.MODE_PRIVATE).edit().putString(RecentKey, recent.joinToString("\n")).apply()

@OptIn(androidx.compose.material3.ExperimentalMaterial3Api::class)
/** Emoji picker shown in place of the keyboard: recently used first, then the desktop picker's groups. */
@Composable
fun EmojiPanel(onPick: (String) -> Unit, modifier: Modifier = Modifier) {
    val context = LocalContext.current
    var recent by remember { mutableStateOf(loadRecent(context)) }
    val tabs = remember(recent.isEmpty()) {
        if (recent.isEmpty()) Categories.map { it.title to it.icon } else listOf("Recent" to "🕒") + Categories.map { it.title to it.icon }
    }
    var selected by rememberSaveable { mutableIntStateOf(0) }
    val grid = rememberLazyGridState()
    val items = when {
        recent.isNotEmpty() && selected == 0 -> recent
        else -> Categories[(selected - if (recent.isEmpty()) 0 else 1).coerceIn(0, Categories.lastIndex)].items
    }
    LaunchedEffect(selected) { grid.scrollToItem(0) }

    Column(modifier.fillMaxWidth().height(300.dp)) {
        PrimaryScrollableTabRow(selectedTabIndex = selected.coerceAtMost(tabs.lastIndex), edgePadding = 0.dp) {
            tabs.forEachIndexed { index, (title, icon) ->
                Tab(
                    selected = index == selected,
                    onClick = { selected = index },
                    text = { Text(icon, fontSize = 20.sp) },
                    modifier = Modifier.semantics { contentDescription = title },
                )
            }
        }
        LazyVerticalGrid(columns = GridCells.Adaptive(44.dp), state = grid, modifier = Modifier.fillMaxWidth()) {
            items(items, key = { it }) { emoji ->
                Box(
                    Modifier.size(44.dp).clickable {
                        onPick(emoji)
                        if (recent.isEmpty()) selected += 1 // a Recent tab appears in front; stay on this group
                        recent = (listOf(emoji) + recent.filter { it != emoji }).take(MaxRecent)
                        saveRecent(context, recent)
                    },
                    contentAlignment = Alignment.Center,
                ) { Text(emoji, fontSize = 26.sp, color = MaterialTheme.colorScheme.onSurface) }
            }
        }
    }
}
