---
type: fix
---

- `lore-credential`: Fixed a long-running process, such as the Lore service or an application
  using the C API, missing a sign-in or sign-out that another process made, such as
  `lore auth login`, until it restarted. A read of the stored sign-ins now reads the file again
  when another process has changed it.
