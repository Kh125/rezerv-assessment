-- MySQL 8 schema reference (managed at runtime via EF Core migrations in Rezerv.Infrastructure/Migrations).
CREATE TABLE customer (
  id INT NOT NULL AUTO_INCREMENT PRIMARY KEY,
  first_name VARCHAR(100) NOT NULL,
  last_name VARCHAR(100) NOT NULL,
  email VARCHAR(255) NOT NULL
);
CREATE TABLE product (
  id INT NOT NULL AUTO_INCREMENT PRIMARY KEY,
  name VARCHAR(150) NOT NULL,
  description VARCHAR(500) NOT NULL,
  price DECIMAL(12,2) NOT NULL,
  currency CHAR(3) NOT NULL DEFAULT 'SGD',
  payment_type VARCHAR(20) NOT NULL -- OneTime | Recurring
);
CREATE TABLE `transaction` (
  id BIGINT NOT NULL AUTO_INCREMENT PRIMARY KEY,
  customer_id INT NOT NULL,
  product_id INT NOT NULL,
  invoice_no VARCHAR(50) NOT NULL,
  idempotency_key VARCHAR(100) NOT NULL,
  request_hash CHAR(64) NOT NULL,
  amount DECIMAL(12,2) NOT NULL,
  currency CHAR(3) NOT NULL,
  status VARCHAR(20) NOT NULL DEFAULT 'Pending', -- Pending | Succeeded | Failed
  payment_channel VARCHAR(20) NULL,
  masked_card_no VARCHAR(30) NULL,
  provider_ref VARCHAR(50) NULL,
  resp_code VARCHAR(10) NULL,
  resp_desc VARCHAR(100) NULL,
  payment_token VARCHAR(500) NULL,
  redirect_url VARCHAR(1000) NULL,
  created_at DATETIME NOT NULL,
  paid_at DATETIME NULL,
  UNIQUE KEY uq_transaction_invoice_no (invoice_no),
  UNIQUE KEY uq_transaction_idempotency_key (idempotency_key),
  KEY ix_transaction_customer_id (customer_id),
  KEY ix_transaction_status (status),
  CONSTRAINT fk_transaction_customer FOREIGN KEY (customer_id) REFERENCES customer(id),
  CONSTRAINT fk_transaction_product FOREIGN KEY (product_id) REFERENCES product(id)
);
CREATE TABLE customer_card (
  id INT NOT NULL AUTO_INCREMENT PRIMARY KEY,
  customer_id INT NOT NULL,
  customer_token VARCHAR(100) NOT NULL,
  masked_card_no VARCHAR(30) NOT NULL,
  created_at DATETIME NOT NULL,
  UNIQUE KEY uq_customer_card_token (customer_id, customer_token),
  CONSTRAINT fk_customer_card_customer FOREIGN KEY (customer_id) REFERENCES customer(id)
);
INSERT INTO customer (id, first_name, last_name, email) VALUES
  (1,'Aisha','Tan','aisha@example.com'),(2,'Daniel','Lim','daniel@example.com'),(3,'Mei','Chen','mei@example.com');
INSERT INTO product (id, name, description, price, currency, payment_type) VALUES
  (1,'Starter Pack','One-time starter pack',19.90,'SGD','OneTime'),
  (2,'Workshop Seat','One-time workshop seat',49.00,'SGD','OneTime'),
  (3,'Monthly Membership','Monthly membership, card saved for renewal',29.90,'SGD','Recurring'),
  (4,'Pro Membership','Pro monthly membership, card saved for renewal',79.90,'SGD','Recurring');
