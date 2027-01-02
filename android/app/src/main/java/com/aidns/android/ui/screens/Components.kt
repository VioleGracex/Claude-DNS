package com.aidns.android.ui.screens

import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ColumnScope
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.selection.toggleable
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.rounded.ChevronRight
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.Icon
import androidx.compose.material3.OutlinedTextFieldDefaults
import androidx.compose.material3.Surface
import androidx.compose.material3.Switch
import androidx.compose.material3.SwitchDefaults
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.aidns.android.ui.theme.LocalAiDnsPalette

@Composable
fun SectionTitle(text: String) {
    Text(
        text,
        color = LocalAiDnsPalette.current.textSecondary,
        fontWeight = FontWeight.SemiBold,
        fontSize = 14.sp,
        modifier = Modifier.padding(start = 4.dp, top = 10.dp)
    )
}

@Composable
fun Card(border: Color? = null, content: @Composable ColumnScope.() -> Unit) {
    val palette = LocalAiDnsPalette.current
    Surface(
        shape = RoundedCornerShape(18.dp),
        color = palette.surface1,
        border = BorderStroke(1.dp, border ?: palette.borderSubtle),
        modifier = Modifier.fillMaxWidth()
    ) { Column(content = content) }
}

@Composable
fun RowDivider() = HorizontalDivider(
    color = LocalAiDnsPalette.current.borderSubtle,
    modifier = Modifier.padding(horizontal = 16.dp)
)

@Composable
private fun RowText(title: String, subtitle: String?, modifier: Modifier) {
    val palette = LocalAiDnsPalette.current
    Column(modifier, verticalArrangement = Arrangement.spacedBy(2.dp)) {
        Text(title, color = palette.textPrimary, fontWeight = FontWeight.Medium, fontSize = 16.sp)
        if (!subtitle.isNullOrBlank()) {
            Text(subtitle, color = palette.textSecondary, fontSize = 13.sp, lineHeight = 18.sp)
        }
    }
}

/** A row that opens something. */
@Composable
fun LinkRow(title: String, subtitle: String? = null, icon: ImageVector? = null, onClick: () -> Unit) {
    val palette = LocalAiDnsPalette.current
    Row(
        Modifier
            .fillMaxWidth()
            .clickable(role = Role.Button, onClick = onClick)
            .heightIn(min = 60.dp)
            .padding(horizontal = 16.dp, vertical = 12.dp),
        verticalAlignment = Alignment.CenterVertically
    ) {
        if (icon != null) {
            Icon(icon, null, tint = palette.accent, modifier = Modifier.size(24.dp))
            Spacer(Modifier.width(14.dp))
        }
        RowText(title, subtitle, Modifier.weight(1f))
        Icon(Icons.Rounded.ChevronRight, null, tint = palette.textMuted)
    }
}

/** The whole row switches, not only the small switch. */
@Composable
fun SwitchRow(title: String, subtitle: String? = null, checked: Boolean, onChange: (Boolean) -> Unit) {
    val palette = LocalAiDnsPalette.current
    Row(
        Modifier
            .fillMaxWidth()
            .toggleable(value = checked, role = Role.Switch, onValueChange = onChange)
            .heightIn(min = 60.dp)
            .padding(horizontal = 16.dp, vertical = 10.dp),
        verticalAlignment = Alignment.CenterVertically
    ) {
        RowText(title, subtitle, Modifier.weight(1f).padding(end = 12.dp))
        Switch(
            checked = checked,
            onCheckedChange = null,
            colors = SwitchDefaults.colors(
                checkedThumbColor = Color.White,
                checkedTrackColor = palette.good.copy(alpha = 0.75f),
                uncheckedThumbColor = palette.textSecondary,
                uncheckedTrackColor = palette.surface2,
                uncheckedBorderColor = palette.borderStrong
            )
        )
    }
}

@Composable
fun fieldColors() = LocalAiDnsPalette.current.let { p ->
    OutlinedTextFieldDefaults.colors(
        focusedBorderColor = p.accent,
        unfocusedBorderColor = p.borderStrong,
        focusedTextColor = p.textPrimary,
        unfocusedTextColor = p.textPrimary,
        cursorColor = p.accent,
        focusedLabelColor = p.textSecondary,
        unfocusedLabelColor = p.textSecondary
    )
}
