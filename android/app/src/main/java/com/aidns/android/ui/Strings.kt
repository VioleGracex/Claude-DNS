package com.aidns.android.ui

import com.aidns.android.core.AppLang

/** Interface text: English and Russian side by side at the place of use. */
class Tr(val ru: Boolean) {
    operator fun invoke(en: String, ru: String): String = if (this.ru) ru else en
}

fun trFor(lang: AppLang): Tr = Tr(lang == AppLang.RU)
