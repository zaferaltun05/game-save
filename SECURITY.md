# Security

Please report problems privately with "Report a vulnerability" on the Security tab of the repository, not in an issue.

## What is protected, and how

- **Other computers:** the server listens only on `127.0.0.1`.
- **Other websites:** `Host` must be exactly the own address (against DNS rebinding). A foreign `Origin` or `Sec-Fetch-Site` gets
  403, also when reading. Changes need `application/json`, so a plain form cannot send anything. There are no CORS headers.
- **Files of the computer:** the page consists of a fixed list of files; no address becomes a path. A restore writes only inside
  the save folder; names with `..`, drives, streams or tricky ends are refused. Links are not followed when reading.
- **Save folder:** a restore removes files, so drives, whole profiles, Windows, network folders and the vault are refused.
- **Names, notes and tags** are put into the page as text, never as HTML. The Content Security Policy allows no inline scripts.
- **Contents** are checked against their SHA-256 before a restore, a comparison and an export.
- **Two programs** cannot use a vault at the same time.

- **Other accounts of the computer:** every start makes a new random key. It is behind `#` in the link of the page and comes back
  in a header; without it every request to the API gets 401. A second start learns the link through a named pipe that only
  the same Windows user can open. Only the ZIP download has the key in its address, because a link cannot send a header.

GameSave sends nothing to the internet.

## What is not protected

- Programs of the same user can read the vault and find the key. Other accounts can read the vault if Windows lets them read its
  folder. Backups are compressed, not encrypted.
- SHA-256 finds damage, not a person who changes contents and catalogue together.
