```
openssl req -x509 -newkey rsa:3072 -sha256 -days 3650 -subj "/CN=Campuchia SePay Key Protection" -keyout receiving.key -out receiving.crt
openssl pkcs12 -export -inkey receiving.key -in receiving.crt -out receiving.pfx
openssl pkcs12 -in receiving.pfx -info -noout
```

1. openssl req -x509 ... creates two files. receiving.key contains the RSA private key, encrypted with the passphrase you enter. receiving.crt contains the self-signed certificate, which includes the matching public key. -days 3650 gives the certificate roughly ten years of validity.

2. openssl pkcs12 -export ... bundles both files into receiving.pfx. OpenSSL asks for the private-key passphrase so it can read receiving.key, then asks for a PFX export password to protect the bundle. The export password is the value Campuchia needs for SePay.KeyCertificatePassword.

3. openssl pkcs12 -in receiving.pfx -info -noout checks the bundle. Enter the export password. OpenSSL verifies that it can open the file and prints information about its contents without printing the private key. This step makes no changes.

