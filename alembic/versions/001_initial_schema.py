"""initial schema

Revision ID: 001
Revises:
Create Date: 2024-01-01 00:00:00.000000
"""
from alembic import op
import sqlalchemy as sa

revision = '001'
down_revision = None
branch_labels = None
depends_on = None


def upgrade() -> None:
    op.create_table(
        'students',
        sa.Column('id', sa.Integer(), nullable=False),
        sa.Column('name', sa.String(length=50), nullable=False),
        sa.Column('grade', sa.Integer(), nullable=False),
        sa.Column('avatar_color', sa.String(length=20), nullable=True),
        sa.Column('created_at', sa.DateTime(), nullable=True),
        sa.Column('last_active_at', sa.DateTime(), nullable=True),
        sa.PrimaryKeyConstraint('id')
    )

    op.create_table(
        'practice_sessions',
        sa.Column('id', sa.Integer(), nullable=False),
        sa.Column('student_id', sa.Integer(), nullable=False),
        sa.Column('subject', sa.String(length=30), nullable=False),
        sa.Column('grade', sa.Integer(), nullable=False),
        sa.Column('chapter', sa.String(length=100), nullable=True),
        sa.Column('session_type', sa.String(length=20), nullable=True),
        sa.Column('total', sa.Integer(), nullable=True),
        sa.Column('correct', sa.Integer(), nullable=True),
        sa.Column('started_at', sa.DateTime(), nullable=True),
        sa.Column('completed_at', sa.DateTime(), nullable=True),
        sa.ForeignKeyConstraint(['student_id'], ['students.id']),
        sa.PrimaryKeyConstraint('id')
    )

    op.create_table(
        'student_answers',
        sa.Column('id', sa.Integer(), nullable=False),
        sa.Column('session_id', sa.Integer(), nullable=False),
        sa.Column('question_id', sa.String(length=50), nullable=False),
        sa.Column('student_answer', sa.String(length=500), nullable=True),
        sa.Column('is_correct', sa.Boolean(), nullable=True),
        sa.Column('time_spent_secs', sa.Integer(), nullable=True),
        sa.Column('ai_hint_used', sa.Boolean(), nullable=True),
        sa.Column('answered_at', sa.DateTime(), nullable=True),
        sa.ForeignKeyConstraint(['session_id'], ['practice_sessions.id']),
        sa.PrimaryKeyConstraint('id')
    )

    op.create_table(
        'wrong_answers',
        sa.Column('id', sa.Integer(), nullable=False),
        sa.Column('student_id', sa.Integer(), nullable=False),
        sa.Column('question_id', sa.String(length=50), nullable=False),
        sa.Column('subject', sa.String(length=30), nullable=False),
        sa.Column('grade', sa.Integer(), nullable=False),
        sa.Column('wrong_count', sa.Integer(), nullable=True),
        sa.Column('last_wrong_at', sa.DateTime(), nullable=True),
        sa.Column('next_review_at', sa.DateTime(), nullable=True),
        sa.Column('review_count', sa.Integer(), nullable=True),
        sa.Column('mastered', sa.Boolean(), nullable=True),
        sa.Column('student_note', sa.Text(), nullable=True),
        sa.ForeignKeyConstraint(['student_id'], ['students.id']),
        sa.PrimaryKeyConstraint('id')
    )

    op.create_table(
        'chat_sessions',
        sa.Column('id', sa.Integer(), nullable=False),
        sa.Column('student_id', sa.Integer(), nullable=False),
        sa.Column('question_id', sa.String(length=50), nullable=True),
        sa.Column('subject', sa.String(length=30), nullable=True),
        sa.Column('messages', sa.Text(), nullable=True),
        sa.Column('created_at', sa.DateTime(), nullable=True),
        sa.Column('tokens_used', sa.Integer(), nullable=True),
        sa.ForeignKeyConstraint(['student_id'], ['students.id']),
        sa.PrimaryKeyConstraint('id')
    )

    op.create_table(
        'student_progress',
        sa.Column('id', sa.Integer(), nullable=False),
        sa.Column('student_id', sa.Integer(), nullable=False),
        sa.Column('subject', sa.String(length=30), nullable=False),
        sa.Column('snapshot_date', sa.Date(), nullable=False),
        sa.Column('questions_done', sa.Integer(), nullable=True),
        sa.Column('correct_rate', sa.Float(), nullable=True),
        sa.Column('streak_days', sa.Integer(), nullable=True),
        sa.ForeignKeyConstraint(['student_id'], ['students.id']),
        sa.PrimaryKeyConstraint('id'),
        sa.UniqueConstraint('student_id', 'subject', 'snapshot_date', name='uq_progress')
    )


def downgrade() -> None:
    op.drop_table('student_progress')
    op.drop_table('chat_sessions')
    op.drop_table('wrong_answers')
    op.drop_table('student_answers')
    op.drop_table('practice_sessions')
    op.drop_table('students')
