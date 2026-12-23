package com.soundlink

import android.animation.ValueAnimator
import android.os.Bundle
import androidx.activity.ComponentActivity
import androidx.activity.compose.setContent
import androidx.activity.enableEdgeToEdge
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.WindowInsets
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.safeDrawing
import androidx.compose.foundation.layout.windowInsetsPadding
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.SnackbarHost
import androidx.compose.material3.SnackbarHostState
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.lifecycle.ViewModelProvider
import kotlinx.coroutines.flow.collectLatest

class MainActivity : ComponentActivity() {
    private val remote by lazy { ViewModelProvider(this)[RemoteViewModel::class.java] }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        enableEdgeToEdge()
        setContent {
            val vm = remote
            SoundLinkTheme(vm.options) {
                var opening by remember {
                    mutableStateOf(savedInstanceState == null && ValueAnimator.areAnimatorsEnabled())
                }
                val snackbar = remember { SnackbarHostState() }
                LaunchedEffect(vm) {
                    vm.messages.collectLatest { snackbar.showSnackbar(it) }
                }
                Box(Modifier.fillMaxSize().background(MaterialTheme.colorScheme.surface)
                    .windowInsetsPadding(WindowInsets.safeDrawing)) {
                    if (opening) LaunchMotion { opening = false }
                    else {
                        Player(vm)
                        SnackbarHost(snackbar, Modifier.align(Alignment.BottomCenter))
                    }
                }
                if (!opening) RemotePanel(vm)
            }
        }
    }

    override fun onStart() {
        super.onStart()
        remote.onVisible()
    }

    override fun onStop() {
        if (!isChangingConfigurations) remote.onHidden()
        super.onStop()
    }
}
