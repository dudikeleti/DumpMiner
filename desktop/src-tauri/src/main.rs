// A release build is a GUI program: no console window on Windows.
#![cfg_attr(not(debug_assertions), windows_subsystem = "windows")]

fn main() {
    dumpminer_desktop::run();
}
