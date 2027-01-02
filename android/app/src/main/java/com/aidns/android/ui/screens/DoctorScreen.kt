package com.aidns.android.ui.screens

import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ExperimentalLayoutApi
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.KeyboardActions
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.material3.AssistChip
import androidx.compose.material3.Button
import androidx.compose.material3.ButtonDefaults
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalFocusManager
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.aidns.android.ui.DoctorUiState
import com.aidns.android.ui.Tr
import com.aidns.android.ui.theme.LocalAiDnsPalette

@OptIn(ExperimentalLayoutApi::class)
@Composable
fun DoctorScreen(
    state: DoctorUiState,
    tr: Tr,
    onQueryChange: (String) -> Unit,
    onRun: (String) -> Unit
) {
    val palette = LocalAiDnsPalette.current
    val focus = LocalFocusManager.current
    var showSteps by rememberSaveable { mutableStateOf(false) }
    val run = { host: String ->
        if (host.isNotBlank() && !state.running) {
            focus.clearFocus()
            onQueryChange(host)
            onRun(host)
        }
    }

    LazyColumn(
        modifier = Modifier.fillMaxSize().padding(horizontal = 16.dp),
        verticalArrangement = Arrangement.spacedBy(12.dp)
    ) {
        item {
            Column(Modifier.padding(top = 8.dp), verticalArrangement = Arrangement.spacedBy(10.dp)) {
                OutlinedTextField(
                    value = state.query,
                    onValueChange = onQueryChange,
                    label = { Text(tr("Site address", "Адрес сайта")) },
                    placeholder = { Text("example.com", color = palette.textMuted) },
                    singleLine = true,
                    colors = fieldColors(),
                    keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Uri, imeAction = ImeAction.Go),
                    keyboardActions = KeyboardActions(onGo = { run(state.query) }),
                    modifier = Modifier.fillMaxWidth()
                )
                FlowRow(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                    for (h in listOf("claude.ai", "gemini.google.com", "chatgpt.com", "discord.com")) {
                        AssistChip(onClick = { run(h) }, label = { Text(h, fontSize = 14.sp, color = palette.textPrimary) })
                    }
                }
                Button(
                    onClick = { run(state.query) },
                    enabled = !state.running && state.query.isNotBlank(),
                    colors = ButtonDefaults.buttonColors(containerColor = palette.accent, contentColor = Color.White),
                    shape = RoundedCornerShape(16.dp),
                    modifier = Modifier.fillMaxWidth().heightIn(min = 52.dp)
                ) {
                    if (state.running) CircularProgressIndicator(color = palette.textPrimary, strokeWidth = 2.dp, modifier = Modifier.size(22.dp))
                    else Text(tr("Check", "Проверить"), fontSize = 16.sp, fontWeight = FontWeight.SemiBold)
                }
            }
        }

        val res = state.result
        if (res != null && !state.running) {
            item {
                val tone = toneColor(res.tone)
                Card(border = tone) {
                    Column(Modifier.padding(16.dp), verticalArrangement = Arrangement.spacedBy(6.dp)) {
                        if (res.host.isNotBlank()) Text(res.host, color = palette.textSecondary, fontSize = 14.sp)
                        Text(res.verdict, color = tone, fontWeight = FontWeight.Bold, fontSize = 20.sp)
                        Text(res.summary, color = palette.textPrimary, fontSize = 15.sp, lineHeight = 21.sp)
                    }
                }
            }
            if (res.steps.isNotEmpty()) item {
                TextButton(onClick = { showSteps = !showSteps }) {
                    Text(
                        if (showSteps) tr("Hide details", "Скрыть подробности") else tr("Show details", "Показать подробности"),
                        color = palette.accent, fontSize = 15.sp
                    )
                }
            }
            if (showSteps) items(res.steps, key = { it.id }) { step ->
                Card {
                    Column(Modifier.padding(16.dp), verticalArrangement = Arrangement.spacedBy(4.dp)) {
                        Text(step.title, color = toneColor(step.tone), fontWeight = FontWeight.SemiBold, fontSize = 14.sp)
                        Text(step.summary, color = palette.textPrimary, fontSize = 14.sp, lineHeight = 20.sp)
                        step.details.forEach { Text(it, color = palette.textSecondary, fontSize = 13.sp) }
                    }
                }
            }
        }
        item { Spacer(Modifier.height(12.dp)) }
    }
}

@Composable
private fun toneColor(tone: String): Color = LocalAiDnsPalette.current.let {
    when (tone) {
        "good" -> it.good
        "warn" -> it.warn
        "danger" -> it.danger
        "info" -> it.info
        else -> it.textSecondary
    }
}
