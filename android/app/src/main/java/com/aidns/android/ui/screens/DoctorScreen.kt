package com.aidns.android.ui.screens

import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ExperimentalLayoutApi
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.rounded.MedicalServices
import androidx.compose.material3.AssistChip
import androidx.compose.material3.Button
import androidx.compose.material3.ButtonDefaults
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.Icon
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.aidns.android.ui.DoctorUiState
import com.aidns.android.ui.UiStrings
import com.aidns.android.ui.theme.LocalAiDnsPalette

@OptIn(ExperimentalLayoutApi::class)
@Composable
fun DoctorScreen(
    doctorState: DoctorUiState,
    strings: UiStrings,
    onQueryChange: (String) -> Unit,
    onRunDoctor: (String) -> Unit
) {
    val palette = LocalAiDnsPalette.current
    val quickHosts = listOf("claude.ai", "api.anthropic.com", "gemini.google.com", "chatgpt.com")

    LazyColumn(
        modifier = Modifier
            .fillMaxSize()
            .padding(horizontal = 16.dp),
        verticalArrangement = Arrangement.spacedBy(12.dp)
    ) {
        item { Spacer(Modifier.height(6.dp)) }

        item {
            Surface(
                shape = RoundedCornerShape(14.dp),
                color = palette.surface1,
                border = BorderStroke(1.dp, palette.borderSubtle),
                modifier = Modifier.fillMaxWidth()
            ) {
                Column(
                    modifier = Modifier.padding(14.dp),
                    verticalArrangement = Arrangement.spacedBy(10.dp)
                ) {
                    Text(strings.doctorTitle, color = palette.textPrimary, fontWeight = FontWeight.Bold, fontSize = 16.sp)
                    OutlinedTextField(
                        value = doctorState.query,
                        onValueChange = onQueryChange,
                        placeholder = { Text(strings.doctorPlaceholder, color = palette.textMuted) },
                        singleLine = true,
                        modifier = Modifier.fillMaxWidth()
                    )
                    FlowRow(
                        horizontalArrangement = Arrangement.spacedBy(8.dp),
                        verticalArrangement = Arrangement.spacedBy(4.dp)
                    ) {
                        for (h in quickHosts) {
                            AssistChip(
                                onClick = {
                                    onQueryChange(h)
                                    onRunDoctor(h)
                                },
                                label = { Text(h, fontSize = 11.sp, fontFamily = FontFamily.Monospace) }
                            )
                        }
                    }
                    Button(
                        onClick = { onRunDoctor(doctorState.query) },
                        enabled = !doctorState.running,
                        colors = ButtonDefaults.buttonColors(containerColor = palette.accent, contentColor = Color.White),
                        shape = RoundedCornerShape(10.dp),
                        modifier = Modifier
                            .fillMaxWidth()
                            .height(44.dp)
                    ) {
                        if (doctorState.running) {
                            CircularProgressIndicator(color = Color.White, strokeWidth = 2.dp, modifier = Modifier.size(18.dp))
                        } else {
                            Icon(Icons.Rounded.MedicalServices, null, modifier = Modifier.size(18.dp))
                        }
                        Spacer(Modifier.width(8.dp))
                        Text(strings.doctorCheck, fontWeight = FontWeight.SemiBold)
                    }
                }
            }
        }

        doctorState.result?.let { res ->
            item {
                val toneColor = when (res.tone) {
                    "good" -> palette.good
                    "warn" -> palette.warn
                    "danger" -> palette.danger
                    else -> palette.info
                }
                Surface(
                    shape = RoundedCornerShape(14.dp),
                    color = toneColor.copy(alpha = 0.14f),
                    border = BorderStroke(1.dp, toneColor.copy(alpha = 0.45f)),
                    modifier = Modifier.fillMaxWidth()
                ) {
                    Column(
                        modifier = Modifier.padding(14.dp),
                        verticalArrangement = Arrangement.spacedBy(4.dp)
                    ) {
                        Row(
                            modifier = Modifier.fillMaxWidth(),
                            horizontalArrangement = Arrangement.SpaceBetween,
                            verticalAlignment = Alignment.CenterVertically
                        ) {
                            Text(res.verdict, color = toneColor, fontWeight = FontWeight.Bold, fontSize = 15.sp)
                            Text("${res.elapsedMs} ms", color = palette.textSecondary, fontSize = 11.sp, fontFamily = FontFamily.Monospace)
                        }
                        Text(res.summary, color = palette.textPrimary, fontSize = 13.sp, lineHeight = 18.sp)
                    }
                }
            }

            items(res.steps, key = { it.id }) { step ->
                val stepColor = when (step.tone) {
                    "good" -> palette.good
                    "warn" -> palette.warn
                    "danger" -> palette.danger
                    "info" -> palette.info
                    else -> palette.textMuted
                }
                Surface(
                    shape = RoundedCornerShape(12.dp),
                    color = palette.surface1,
                    border = BorderStroke(1.dp, palette.borderSubtle),
                    modifier = Modifier.fillMaxWidth()
                ) {
                    Column(
                        modifier = Modifier.padding(14.dp),
                        verticalArrangement = Arrangement.spacedBy(4.dp)
                    ) {
                        Text(step.title, color = stepColor, fontWeight = FontWeight.SemiBold, fontSize = 13.sp)
                        Text(step.summary, color = palette.textPrimary, fontSize = 13.sp)
                        for (d in step.details) {
                            Text(d, color = palette.textMuted, fontSize = 11.sp, fontFamily = FontFamily.Monospace)
                        }
                    }
                }
            }
        }

        item { Spacer(Modifier.height(16.dp)) }
    }
}
