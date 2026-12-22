package consumer

import example.greeting
import example.onlyJvm
import example.platformName

fun main() = println(greeting() + platformName() + onlyJvm().name)
