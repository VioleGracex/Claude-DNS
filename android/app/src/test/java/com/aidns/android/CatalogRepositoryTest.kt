package com.aidns.android

import com.aidns.android.core.CatalogRepository
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertTrue
import org.junit.Test
import java.io.File

class CatalogRepositoryTest {
    @Test
    fun loadsAndValidatesSharedProfilesJson() {
        val candidates = listOf(
            File("../src/app/profiles.json"),
            File("../../src/app/profiles.json"),
            File("src/main/assets/profiles.json")
        )
        val file = candidates.firstOrNull { it.exists() }
        assertNotNull("Expected profiles.json to exist", file)

        val catalog = file!!.inputStream().use { CatalogRepository.loadFromStream(it) }
        assertEquals(1, catalog.schema)
        assertTrue(catalog.profiles.size >= 15)
        assertNotNull(catalog.defaultProfile)
        assertTrue(catalog.targets.contains("api.anthropic.com"))
        assertTrue(catalog.targets.contains("claude.ai"))
        assertTrue(catalog.retired.any { it.id == "xbox-dns.ru" })
    }
}
